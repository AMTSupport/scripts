// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace AMT.PowerShell.Common.Commands.Blob;

internal static class BlobOperations {
    private const int MaxRedirects = 5;

    private static readonly HttpClient SharedHttpClient = new(new HttpClientHandler { AllowAutoRedirect = false });

    // Injectable seams for testing
    internal static Func<string, byte[]>? FileReaderOverride { get; set; }
    internal static Func<string, string, IEnumerable<string>>? DirectoryEnumeratorOverride { get; set; }
    internal static Func<string, string>? HttpGetXmlOverride { get; set; }
    internal static Func<string, string?>? HttpHeadMD5Override { get; set; }
    internal static Action<string, string>? HttpDownloadOverride { get; set; }

    // Parse SAS token into a URL query string, URL-encoding the sig component.
    internal static string ParseSasQueryString(string sasToken) {
        var parts = new List<string>();
        foreach (var field in sasToken.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries)) {
            var separator = field.IndexOf('=');
            if (separator <= 0) {
                continue;
            }

            var key = field.Substring(0, separator);
            var rawValue = field.Substring(separator + 1);
            var value = key.Equals("sig", StringComparison.OrdinalIgnoreCase)
                ? EncodeSasValue(rawValue)
                : rawValue;
            parts.Add($"{key}={value}");
        }

        return string.Join("&", parts);
    }

    // Percent-encode a SAS signature without double-encoding existing escapes.
    private static string EncodeSasValue(string value) {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++) {
            var c = value[i];
            if (c == '%' && i + 2 < value.Length && IsHex(value[i + 1]) && IsHex(value[i + 2])) {
                builder.Append(value, i, 3);
                i += 2;
            } else if (IsUnreserved(c)) {
                builder.Append(c);
            } else {
                builder.Append(Uri.EscapeDataString(c.ToString()));
            }
        }

        return builder.ToString();
    }

    private static bool IsHex(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static bool IsUnreserved(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
        c == '-' || c == '.' || c == '_' || c == '~';

    // Compute MD5 and return as base64 — matches Azure blob Content-MD5 format.
    internal static string ComputeHash(string filePath) {
        var bytes = FileReaderOverride is not null
            ? FileReaderOverride(filePath)
            : File.ReadAllBytes(filePath);

#pragma warning disable CA5351 // MD5 required for Azure blob compatibility
        using var md5 = MD5.Create();
#pragma warning restore CA5351
        var hash = md5.ComputeHash(bytes);
        return Convert.ToBase64String(hash);
    }

    // Scan directory for a file whose blob-compatible MD5 matches hash.
    // Returns full path of first match, or null.
    internal static string? FindFileByHash(string hash, string directory, string filter = "*") {
        IEnumerable<string> files;
        if (DirectoryEnumeratorOverride is not null) {
            files = DirectoryEnumeratorOverride(directory, filter);
        } else {
            if (!Directory.Exists(directory)) {
                return null;
            }
            files = Directory.EnumerateFiles(directory, filter, SearchOption.TopDirectoryOnly);
        }

        foreach (var filePath in files) {
            var fileHash = ComputeHash(filePath);
            if (string.Equals(fileHash, hash, StringComparison.Ordinal)) {
                return filePath;
            }
        }

        return null;
    }

    // Enumerate all blobs in an Azure Blob Storage container, following pagination.
    internal static string[] ListBlobs(string containerUrl, string sasQueryString) {
        var allBlobs = new List<string>();
        var marker = string.Empty;

        do {
            var listParams = "restype=container&comp=list&maxresults=500";
            if (!string.IsNullOrEmpty(marker)) {
                listParams += $"&marker={marker}";
            }

            var uri = $"{containerUrl}?{listParams}&{sasQueryString}";
            var xml = GetXml(uri);
            var doc = XDocument.Parse(xml);

            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            foreach (var blob in doc.Descendants(ns + "Blob")) {
                var name = blob.Element(ns + "Name")?.Value;
                if (name is not null) {
                    allBlobs.Add(name);
                }
            }

            marker = doc.Descendants(ns + "NextMarker").FirstOrDefault()?.Value ?? string.Empty;
        } while (!string.IsNullOrEmpty(marker));

        return allBlobs.ToArray();
    }

    // Retrieve the Content-MD5 header for a blob via HEAD request.
    internal static string? GetBlobMD5(string blobUri) {
        GetHttpsUri(blobUri);
        if (HttpHeadMD5Override is not null) {
            return HttpHeadMD5Override(blobUri);
        }

        using var response = Send(HttpMethod.Head, blobUri);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.TryGetValues("Content-MD5", out var values)) {
            return values.FirstOrDefault();
        }

        return null;
    }

    // Download blob content to outPath.
    internal static void DownloadBlob(string blobUri, string outPath) {
        GetHttpsUri(blobUri);
        if (HttpDownloadOverride is not null) {
            HttpDownloadOverride(blobUri, outPath);
            return;
        }

        using var response = Send(HttpMethod.Get, blobUri);
        response.EnsureSuccessStatusCode();
        var bytes = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        File.WriteAllBytes(outPath, bytes);
    }

    private static string GetXml(string uri) {
        GetHttpsUri(uri);
        if (HttpGetXmlOverride is not null) {
            return HttpGetXmlOverride(uri);
        }

        using var response = Send(HttpMethod.Get, uri);
        response.EnsureSuccessStatusCode();
        return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }

    // Reject non-HTTPS URLs so SAS credentials are never sent in clear text.
    private static Uri GetHttpsUri(string uri) {
        var parsed = new Uri(uri, UriKind.Absolute);
        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) {
            throw new ArgumentException("Blob requests that carry a SAS credential must use HTTPS.", nameof(uri));
        }

        return parsed;
    }

    // Follow redirects manually so a downgrade to HTTP can be rejected.
    private static HttpResponseMessage Send(HttpMethod method, string uri) {
        var current = GetHttpsUri(uri);
        for (var redirect = 0; redirect <= MaxRedirects; redirect++) {
            using var request = new HttpRequestMessage(method, current);
            var response = SharedHttpClient.SendAsync(request).GetAwaiter().GetResult();
            if (!IsRedirect(response.StatusCode)) {
                return response;
            }

            var location = response.Headers.Location;
            response.Dispose();
            if (location is null) {
                throw new HttpRequestException("Redirect response did not include a Location header.");
            }

            current = GetHttpsUri(new Uri(current, location).AbsoluteUri);
        }

        throw new HttpRequestException($"Exceeded the maximum of {MaxRedirects} redirects.");
    }

    private static bool IsRedirect(HttpStatusCode statusCode) {
        switch ((int)statusCode) {
            case 301:
            case 302:
            case 303:
            case 307:
            case 308:
                return true;
            default:
                return false;
        }
    }
}
