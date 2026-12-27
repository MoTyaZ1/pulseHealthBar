# PowerShell 7. Run with -CheckOnly to validate without changing the installed binaries.
# For native cross-platform checks supply -LinuxGameDir and -MacGameDir (complete game directories).
param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$LinuxGameDir,
    [string]$MacGameDir,
    [switch]$CheckOnly
)
$ErrorActionPreference = 'Stop'
$base = $PSScriptRoot
$game = (Resolve-Path -LiteralPath $GameDir).Path
$Mods = @('Pulse Health Bar')
Add-Type -AssemblyName Microsoft.CodeAnalysis.CSharp
[Reflection.Assembly]::LoadFrom("$game/Mono.Cecil.dll") | Out-Null

function Get-GameReferences($folder, $platform) {
    $refs = [Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
    foreach ($dll in Get-ChildItem -LiteralPath $folder -Filter '*.dll' -File | Sort-Object Name) {
        if ($dll.Name -eq 'DedicatedServer.dll') { continue }
        try { $identity = [Reflection.AssemblyName]::GetAssemblyName($dll.FullName) }
        catch [BadImageFormatException] { continue }
        if ($identity.Name -like 'MonoGame.Framework.*' -and $identity.Name -ne "MonoGame.Framework.$platform.NetStandard") { continue }
        $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($dll.FullName))
    }
    return ,$refs
}

function Build-Assembly($name, $trees, $references) {
    $options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new(
        [Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
    $options = $options.WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithDeterministic($true)
    $compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create($name, $trees, $references, $options)
    $stream = [IO.MemoryStream]::new()
    try {
        $result = $compilation.Emit($stream)
        $result.Diagnostics | Where-Object Severity -ne Hidden | ForEach-Object { Write-Host $_.ToString() }
        if (!$result.Success) { throw "Compilation failed for $name" }
        return ,$stream.ToArray()
    } finally { $stream.Dispose() }
}

function Convert-PlatformAssembly([byte[]]$windowsBytes, $platform) {
    $source = [IO.MemoryStream]::new($windowsBytes)
    $output = [IO.MemoryStream]::new()
    $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($source)
    try {
        $reference = $assembly.MainModule.AssemblyReferences | Where-Object Name -eq 'MonoGame.Framework.Windows.NetStandard'
        if (!$reference) { throw 'Missing Windows MonoGame reference' }
        $reference.Name = "MonoGame.Framework.$platform.NetStandard"
        $options = [Mono.Cecil.WriterParameters]::new()
        $options.DeterministicMvid = $true
        $assembly.Write($output, $options)
        return ,$output.ToArray()
    } finally { $assembly.Dispose(); $source.Dispose(); $output.Dispose() }
}

$folders = [ordered]@{ Windows = $game; Linux = $LinuxGameDir; Mac = $MacGameDir }
$binaries = [ordered]@{}
foreach ($os in $folders.Keys) {
    $platform = if ($os -eq 'Mac') { 'MacOS' } else { $os }
    $folder = $folders[$os]
    if ($folder) {
        $folder = (Resolve-Path -LiteralPath $folder).Path
        $gameVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo("$folder/Barotrauma.dll").FileVersion
        $refs = Get-GameReferences $folder $platform
    } else {
        Write-Warning "$os uses retargeted Windows code. Supply -$($os)GameDir for native API validation."
    }

    foreach ($mod in $Mods) {
        $dir = Join-Path $base $mod
        $name = $mod.Replace(' ', '')
        $manifest = ([xml](Get-Content "$dir/filelist.xml" -Raw)).contentpackage
        $expected = [version]$manifest.modversion
        if ($expected.Build -lt 0) { throw "Expected a three- or four-part modversion for $name" }
        if ($expected.Revision -lt 0) { $expected = [version]"$expected.0" }
        $info = ([xml](Get-Content "$dir/PluginInfo.xml" -Raw)).PluginInfo
        $target = $info.MainAssemblyInfo | Where-Object Platforms -eq $os
        if ($target.AssemblyPath -cne "%ModDir%/bin/$os/$name.dll" -or $target.Targets -ne 'Client') {
            throw "Unexpected PluginInfo.xml target for $name ($os)"
        }
        if ($folder) {
            if ($gameVersion -ne $manifest.gameversion) { throw "Expected game $($manifest.gameversion) for $name, found $gameVersion" }
            $files = @(Get-ChildItem "$dir/Source/*.cs", "$base/Shared/*.cs" -File)
            if (Test-Path -LiteralPath "$base/Shared/ExtraInfo") {
                $files += Get-ChildItem "$base/Shared/ExtraInfo/*.cs" -File
            }
            $trees = [Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
            # Keep version metadata in memory so filelist.xml is the only version source.
            $versionSource = @"
[assembly: System.Reflection.AssemblyVersion("$expected")]
[assembly: System.Reflection.AssemblyMetadata("GameVersion", "$gameVersion")]
"@
            $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText(
                $versionSource, $null, 'Versions.g.cs'))
            foreach ($file in $files | Sort-Object Name) {
                $trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText(
                    [IO.File]::ReadAllText($file.FullName), $null, $file.Name))
            }
            $bytes = Build-Assembly $name $trees $refs
        } else {
            $bytes = Convert-PlatformAssembly $binaries["$dir/bin/Windows/$name.dll"] $platform
        }

        $stream = [IO.MemoryStream]::new($bytes)
        $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($stream)
        try {
            $metadata = $assembly.CustomAttributes | Where-Object { $_.AttributeType.Name -eq 'AssemblyMetadataAttribute' -and $_.ConstructorArguments[0].Value -eq 'GameVersion' }
            if ($assembly.Name.Version -ne $expected -or $metadata.ConstructorArguments[1].Value -ne $manifest.gameversion) {
                throw "Version mismatch between the compiled assembly and filelist.xml for $name"
            }
            $framework = @($assembly.MainModule.AssemblyReferences.Name -like 'MonoGame.Framework.*')
            if ($framework.Count -ne 1 -or $framework[0] -cne "MonoGame.Framework.$platform.NetStandard") {
                throw "Unexpected MonoGame reference for $name ($os)"
            }
            Write-Host "Validated $name $expected ($os)"
        } finally { $assembly.Dispose(); $stream.Dispose() }
        $binaries["$dir/bin/$os/$name.dll"] = $bytes
    }
}

# Do not replace working DLLs when any compilation or validation failed.
if (!$CheckOnly) {
    foreach ($path in $binaries.Keys) {
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
        [IO.File]::WriteAllBytes($path, $binaries[$path])
    }
    Write-Host "Built $($binaries.Count) DLLs."
}
