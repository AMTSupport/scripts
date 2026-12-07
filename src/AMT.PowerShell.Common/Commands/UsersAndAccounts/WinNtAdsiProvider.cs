// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.Collections.Generic;
using System.DirectoryServices.AccountManagement;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AMT.PowerShell.Common.Commands.UsersAndAccounts;

/// <summary>
/// Local machine principal store backed by System.DirectoryServices.AccountManagement.
/// Every entry point is gated by <see cref="IsSupported"/>, so the netstandard facade is
/// never exercised on non-Windows hosts.
/// </summary>
internal sealed class WinNtAdsiProvider : IAdsiProvider {
    public bool IsSupported => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    public IReadOnlyList<AdsiPrincipal> GetGroups() =>
        SearchMachine(ctx => new GroupPrincipal(ctx));

    public AdsiPrincipal GetGroup(string name) {
        using var context = CreateMachineContext();
        using var group = FindNamed(context, name, typeof(GroupPrincipal))
            ?? throw new AdsiResolutionException($"Group '{name}' was not found.", name);

        return ToPrincipal(group);
    }

    public IReadOnlyList<AdsiPrincipal> GetUsers() =>
        SearchMachine(ctx => new UserPrincipal(ctx));

    public AdsiPrincipal GetUser(string name) {
        using var context = CreateMachineContext();
        using var user = FindNamed(context, name, typeof(UserPrincipal))
            ?? throw new AdsiResolutionException($"User '{name}' was not found.", name);

        return ToPrincipal(user);
    }

    public IReadOnlyList<AdsiPrincipal> GetMembers(AdsiPrincipal group) {
        using var context = CreateMachineContext();
        using var groupPrincipal = FindIdentity(context, group, typeof(GroupPrincipal)) as GroupPrincipal
            ?? throw new AdsiResolutionException($"Group '{group.Path}' was not found.", group);

        var members = new List<AdsiPrincipal>();
        using var found = groupPrincipal.GetMembers(recursive: false);
        foreach (var member in found) {
            using (member) {
                members.Add(ToPrincipal(member));
            }
        }

        return members;
    }

    public bool IsMember(AdsiPrincipal group, AdsiPrincipal user) {
        using var context = CreateMachineContext();
        using var groupPrincipal = FindIdentity(context, group, typeof(GroupPrincipal)) as GroupPrincipal
            ?? throw new AdsiResolutionException($"Group '{group.Path}' was not found.", group);
        using var userPrincipal = FindIdentity(context, user, typeof(UserPrincipal));

        try {
            return userPrincipal!.IsMemberOf(groupPrincipal);
        } catch (PrincipalOperationException) {
            return HasMemberWithSid(groupPrincipal, userPrincipal);
        }
    }

    public void AddMember(AdsiPrincipal group, AdsiPrincipal user) {
        using var context = CreateMachineContext();
        using var groupPrincipal = FindIdentity(context, group, typeof(GroupPrincipal)) as GroupPrincipal
            ?? throw new AdsiResolutionException($"Group '{group.Path}' was not found.", group);
        using var userPrincipal = FindIdentity(context, user, typeof(UserPrincipal));
        var sid = userPrincipal!.Sid?.Value
            ?? throw new AdsiResolutionException($"User '{user.Path}' has no security identifier.", user);

        try {
            groupPrincipal.Members.Add(userPrincipal);
        } catch (InvalidOperationException) {
            // Cross-store principals are added by identity instead.
            groupPrincipal.Members.Add(context, IdentityType.Sid, sid);
        }

        groupPrincipal.Save();
    }

    public void RemoveMember(AdsiPrincipal group, AdsiPrincipal user) {
        using var context = CreateMachineContext();
        using var groupPrincipal = FindIdentity(context, group, typeof(GroupPrincipal)) as GroupPrincipal
            ?? throw new AdsiResolutionException($"Group '{group.Path}' was not found.", group);
        using var userPrincipal = FindIdentity(context, user, typeof(UserPrincipal));
        var sid = userPrincipal!.Sid?.Value
            ?? throw new AdsiResolutionException($"User '{user.Path}' has no security identifier.", user);

        try {
            groupPrincipal.Members.Remove(userPrincipal);
        } catch (InvalidOperationException) {
            groupPrincipal.Members.Remove(context, IdentityType.Sid, sid);
        }

        groupPrincipal.Save();
    }

    public IReadOnlyList<GroupObject> GetUserGroups(AdsiPrincipal user) {
        using var context = CreateMachineContext();
        using var userPrincipal = FindIdentity(context, user, typeof(UserPrincipal))
            ?? throw new AdsiResolutionException($"User '{user.Path}' was not found.", user);

        var groups = new List<GroupObject>();
        using var found = userPrincipal.GetGroups();
        foreach (var principal in found) {
            using (principal) {
                if (principal is GroupPrincipal group) {
                    groups.Add(ToGroupObject(group));
                }
            }
        }

        return groups;
    }

    private static IReadOnlyList<AdsiPrincipal> SearchMachine<T>(Func<PrincipalContext, T> createQuery)
        where T : Principal {
        using var context = CreateMachineContext();
        using var query = createQuery(context);
        using var searcher = new PrincipalSearcher(query);
        using var found = searcher.FindAll();

        var results = new List<AdsiPrincipal>();
        foreach (var principal in found) {
            using (principal) {
                results.Add(ToPrincipal(principal));
            }
        }

        return results;
    }

    private static PrincipalContext CreateMachineContext() =>
        new(ContextType.Machine);

    // Named lookups only cover the local machine; member operations use SIDs so
    // domain accounts resolved from a group still work.
    private static Principal? FindNamed(PrincipalContext context, string identity, Type expected) {
        var (domain, name) = SplitIdentity(identity);
        if (!string.IsNullOrEmpty(domain) && !IsLocalDomain(domain)) {
            return null;
        }

        var found = Principal.FindByIdentity(context, IdentityType.SamAccountName, name)
            ?? Principal.FindByIdentity(context, IdentityType.Name, name);

        if (found is null) {
            return null;
        }

        if (expected.IsInstanceOfType(found)) {
            return found;
        }

        found.Dispose();
        return null;
    }

    private static Principal? FindIdentity(PrincipalContext context, AdsiPrincipal principal, Type expected) {
        var found = FindByIdentity(context, principal, expected);
        if (found is not null) {
            return found;
        }

        throw new AdsiResolutionException($"Principal '{principal.Path}' was not found.", principal);
    }

    private static Principal? FindByIdentity(PrincipalContext context, AdsiPrincipal principal, Type expected) {
        Principal? found = null;

        if (!string.IsNullOrEmpty(principal.Sid)) {
            found = Principal.FindByIdentity(context, IdentityType.Sid, principal.Sid);
        }

        if (found is null && !string.IsNullOrEmpty(principal.Name)) {
            found = Principal.FindByIdentity(context, IdentityType.SamAccountName, principal.Name)
                ?? Principal.FindByIdentity(context, IdentityType.Name, principal.Name);
        }

        if (found is null) {
            return null;
        }

        if (expected.IsInstanceOfType(found)) {
            return found;
        }

        found.Dispose();
        return null;
    }

    private static bool HasMemberWithSid(GroupPrincipal group, Principal? user) {
        if (user?.Sid is null) {
            return false;
        }

        using var members = group.GetMembers(recursive: false);
        foreach (var member in members) {
            using (member) {
                if (member.Sid is not null && member.Sid.Equals(user.Sid)) {
                    return true;
                }
            }
        }

        return false;
    }

    private static AdsiPrincipal ToPrincipal(Principal principal) => new(
        NameOf(principal),
        SchemaOf(principal),
        PathOf(principal),
        ParentOf(principal),
        principal.Sid?.Value);

    private static GroupObject ToGroupObject(GroupPrincipal group) {
        var domain = ResolveDomain(group);
        return new GroupObject(domain, NameOf(group), PathOf(group));
    }

    private static string NameOf(Principal principal) {
        var value = string.IsNullOrEmpty(principal.SamAccountName) ? principal.Name : principal.SamAccountName;
        if (string.IsNullOrEmpty(value)) {
            return string.Empty;
        }

        // Domain-qualified SAM names would otherwise duplicate the domain in PathOf.
        var separator = value.LastIndexOf('\\');
        return separator < 0 ? value : value.Substring(separator + 1);
    }

    private static string SchemaOf(Principal principal) => principal switch {
        GroupPrincipal => "Group",
        UserPrincipal => "User",
        _ => string.Equals(principal.StructuralObjectClass, "computer", StringComparison.OrdinalIgnoreCase)
            ? "Computer"
            : principal.StructuralObjectClass
    };

    private static string PathOf(Principal principal) {
        var schema = SchemaOf(principal);
        if (schema is not ("User" or "Group")) {
            return $"WinNT://{ResolveDomain(principal)}/{NameOf(principal)}";
        }

        return $"WinNT://{ResolveDomain(principal)}/{NameOf(principal)},{schema.ToLowerInvariant()}";
    }

    private static string? ParentOf(Principal principal) => $"WinNT://{ResolveDomain(principal)}";

    // Translating the SID keeps the historical domain value: the machine name for
    // local and built-in accounts, the directory name for domain accounts.
    private static string ResolveDomain(Principal principal) {
        try {
            if (principal.Sid?.Translate(typeof(NTAccount)) is NTAccount account) {
                var value = account.Value;
                var separator = value.IndexOf('\\');
                if (separator > 0) {
                    var domain = value.Substring(0, separator);
                    return string.Equals(domain, "BUILTIN", StringComparison.OrdinalIgnoreCase)
                        ? AdsiOperations.ComputerName
                        : domain;
                }
            }
        } catch (IdentityNotMappedException) {
        } catch (SystemException) {
        }

        return principal.Context?.Name ?? AdsiOperations.ComputerName;
    }

    private static (string Domain, string Name) SplitIdentity(string identity) {
        var value = AdsiOperations.StripClassSuffix(identity.Trim());
        const string prefix = "WinNT://";
        if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
            value = value.Substring(prefix.Length);
        }

        var separator = value.LastIndexOfAny(new[] { '/', '\\' });
        return separator < 0
            ? (string.Empty, value)
            : (value.Substring(0, separator), value.Substring(separator + 1));
    }

    private static bool IsLocalDomain(string domain) =>
        string.Equals(domain, AdsiOperations.ComputerName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
        || string.Equals(domain, ".", StringComparison.Ordinal)
        || string.Equals(domain, "localhost", StringComparison.OrdinalIgnoreCase);
}
