Using module ../../Output/PowerShellModules/AMT.PowerShell.Common/AMT.PowerShell.Common.psd1


[CmdletBinding()]
Param(
    [Parameter(Mandatory)]
    [ScriptBlock]$Expression
)

$Script:ExitCode = 0;

Invoke-RunMain $PSCmdlet {
    try {
        & $Expression;
    } catch {
        $Script:ExitCode = 1001;
        Invoke-FailedExit -ExitCode 1001 -ErrorRecord $_;
    }
};

# Invoke-RunMain handles FailedExit and returns normally,
# so the script must end with the recorded code for the host.
if ($Script:ExitCode -ne 0) {
    exit $Script:ExitCode;
}
