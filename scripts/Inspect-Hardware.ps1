# Usage: .\scripts\Inspect-Hardware.ps1 [-OutputPath artifacts/hardware.json]
param([string]$OutputPath)
$ErrorActionPreference = 'Stop'
try {
    $cpu = Get-CimInstance Win32_Processor -ErrorAction SilentlyContinue
} catch { $cpu = $null }
try { $os = Get-CimInstance Win32_OperatingSystem } catch { $os = $null }
try { $gpu = Get-CimInstance Win32_VideoController | Select-Object Name, DriverVersion } catch { $gpu = $null }
$identity = Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\CentralProcessor\0'
$osRegistry = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$nvidia = if (Get-Command nvidia-smi -ErrorAction SilentlyContinue) {
    & nvidia-smi --query-gpu=name,driver_version,memory.total,memory.free,compute_cap --format=csv,nounits
}
$instructionSets = $null
try {
    if (-not ('ArviProcessorFeatures' -as [type])) {
        Add-Type -TypeDefinition @"
using System.Runtime.InteropServices;
public static class ArviProcessorFeatures
{
    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsProcessorFeaturePresent(uint feature);
}
"@
    }
    # Constants from the Windows SDK winnt.h. False means Windows did not report support.
    $instructionSets = [ordered]@{
        SSE42 = [ArviProcessorFeatures]::IsProcessorFeaturePresent(38)
        AVX = [ArviProcessorFeatures]::IsProcessorFeaturePresent(39)
        AVX2 = [ArviProcessorFeatures]::IsProcessorFeaturePresent(40)
        AVX512F = [ArviProcessorFeatures]::IsProcessorFeaturePresent(41)
        NEON = [ArviProcessorFeatures]::IsProcessorFeaturePresent(19)
    }
} catch { Write-Warning 'Windows processor feature query was unavailable.' }
$result = [ordered]@{
    WindowsEdition = $os.Caption
    Windows = $osRegistry.DisplayVersion
    Build = "$($osRegistry.CurrentBuild).$($osRegistry.UBR)"
    Architecture = $env:PROCESSOR_ARCHITECTURE
    CPU = $identity.ProcessorNameString
    Vendor = $identity.VendorIdentifier
    PhysicalCores = $(if ($cpu) { ($cpu | Measure-Object NumberOfCores -Sum).Sum })
    LogicalProcessors = [Environment]::ProcessorCount
    InstructionSets = $instructionSets
    TotalRamKiB = $os.TotalVisibleMemorySize
    FreeRamKiB = $os.FreePhysicalMemory
    DisplayAdapters = $gpu
    NvidiaCsvMiB = $nvidia
    SharedGpuMemory = $null
    Disks = @([IO.DriveInfo]::GetDrives() | Where-Object IsReady | Select-Object Name, AvailableFreeSpace)
    Commands = @(Get-Command ollama,llama-server,llama-bench,dotnet -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Name)
}
$json = $result | ConvertTo-Json -Depth 5
if ($OutputPath) { $json | Set-Content -LiteralPath $OutputPath -Encoding UTF8 }
$json
