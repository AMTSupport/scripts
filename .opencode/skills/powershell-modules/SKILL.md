---
name: powershell-modules
description: Writing PowerShell scripts for tasks and automations.
---

## When to use me

Use this when working on PowerShell code.

## Module Structure

### Imports
Use `Using module <relative>/Output/PowerShellModules/AMT.PowerShell.Common/AMT.PowerShell.Common.psd1` at file top (compile-time binding), NOT `Import-Module`.

### Logging
Use `Invoke-{Info,Warn,Error,Verbose,Debug}` instead of PowerShell `Write` Cmdlets.

### Common Cmdlets
- `Invoke-Write`, `Invoke-Info`, `Invoke-Warn`, `Invoke-Error`, `Invoke-Debug`, `Invoke-Verbose`
- `Enter-Scope`, `Exit-Scope` (flow control)
- `Invoke-FailedExit` (controlled exits)
- `Test-NetworkConnection`, general utilities
- `Get-Flag` returning a flag object (`$flag.Exists()`, `$flag.Set($null)`) for idempotency

### Function Template
```powershell
function Verb-Noun {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)]
        [ValidateNotNullOrEmpty()]
        [String]$Name
    )

    begin { Enter-Scope; }
    end { Exit-Scope -ReturnValue $Local:Result; }

    process {
        @{
            PSPrefix  = '📦';
            PSMessage = "Doing something with '$Name'...";
            PSColour  = 'Green';
        } | Invoke-Write;

        # Implementation
    }
}
```

### Scope Variables
- Use `Script:` scope for module-level config: `$Script:ConfigValue`
- Use `Local:` scope for function-local variables: `$Local:Result`
- Never use global scope

### Exports
For the binary module, add cmdlets to `CmdletsToExport` in `src/AMT.PowerShell.Common/Module/AMT.PowerShell.Common.psd1`.

### Error Handling
```powershell
try {
    # risky operation
} catch {
    Invoke-Error "Description of what failed";
    Invoke-Error $_.Exception.Message;
    Invoke-FailedExit -ExitCode $LASTEXITCODE -DontExit:$NoFail;
}
```

### Defensive Patterns
```powershell
# Network check before downloads
if (-not (Test-NetworkConnection)) {
    Invoke-Error 'No network connection detected.';
    Invoke-FailedExit -ExitCode 9999;
}

# Idempotency with flags
$flag = Get-Flag -Context 'TaskCompleted';
if ($flag.Exists()) {
    Invoke-Debug 'Already completed. Skipping...';
    return;
}
# ... do work ...
$flag.Set($null);
```

### Brace Style
Open brace on same line (per PSScriptAnalyzerSettings.psd1):
```powershell
if ($condition) {
    # code
} else {
    # code
}
```

### Testing
Add tests under `tests/` mirroring the source structure:
- C# cmdlets → `tests/AMT.PowerShell.Common/Commands/**`
- PowerShell integration → `tests/microsoft/windows/DriverLock.Tests.ps1`
- Run single test: `dotnet test tests/AMT.PowerShell.Common/AMT.PowerShell.Common.Tests.csproj --filter "ClassName"`

## Commands
- **Lint**: `Invoke-ScriptAnalyzer -Path src -Recurse -Settings PSScriptAnalyzerSettings.psd1`
- **Test**: `Invoke-Pester -Configuration (Import-PowerShellDataFile tests/PesterConfiguration.psd1)`

## Reference Files
- `src/AMT.PowerShell.Common/Commands/PackageManager/InstallManagedPackageCommand.cs` — canonical cmdlet example
- `src/AMT.PowerShell.Common/Module/AMT.PowerShell.Common.psd1` — export surface
- `PSScriptAnalyzerSettings.psd1` — linter rules
