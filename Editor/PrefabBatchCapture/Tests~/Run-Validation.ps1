param(
    [string]$UnityEditor = 'D:\Editor\UnityEditor\2022.3.62f2c1\Editor\Unity.exe',
    [string]$ExecuteMethod = 'PrefabCaptureValidationEntry.Run'
)
$ErrorActionPreference = 'Stop'
$captureRoot = [IO.Path]::GetFullPath([IO.Path]::Combine($PSScriptRoot, '..'))
$validationRoot = [IO.Path]::Combine($PSScriptRoot, '.validation~')
$validationProject = [IO.Path]::Combine($validationRoot, 'Project')
$editorDirectory = [IO.Path]::Combine($validationProject, 'Assets', 'Editor')
[IO.Directory]::CreateDirectory($editorDirectory) | Out-Null
[IO.Directory]::CreateDirectory([IO.Path]::Combine($validationProject, 'Packages')) | Out-Null
foreach ($source in [IO.Directory]::GetFiles($captureRoot, '*.cs')) {
    [IO.File]::Copy($source, [IO.Path]::Combine($editorDirectory, [IO.Path]::GetFileName($source)), $true)
}
[IO.File]::Copy([IO.Path]::Combine($PSScriptRoot, 'ValidationEntry.cs'), [IO.Path]::Combine($editorDirectory, 'ValidationEntry.cs'), $true)
[IO.File]::Copy([IO.Path]::Combine($PSScriptRoot, 'CaptureActivationProbe.cs'), [IO.Path]::Combine($validationProject, 'Assets', 'CaptureActivationProbe.cs'), $true)
$manifest = '{"dependencies":{"com.unity.ugui":"1.0.0","com.unity.modules.ui":"1.0.0","com.unity.modules.imgui":"1.0.0","com.unity.modules.imageconversion":"1.0.0","com.unity.modules.physics":"1.0.0","com.unity.modules.physics2d":"1.0.0","com.unity.modules.particlesystem":"1.0.0","com.unity.modules.terrain":"1.0.0","com.unity.modules.animation":"1.0.0","com.unity.modules.jsonserialize":"1.0.0"}}'
[IO.File]::WriteAllText([IO.Path]::Combine($validationProject, 'Packages', 'manifest.json'), $manifest, [Text.UTF8Encoding]::new($false))
$logPath = [IO.Path]::Combine($validationRoot, 'Unity.log')
$arguments = '-batchmode -projectPath "' + $validationProject + '" -executeMethod ' + $ExecuteMethod + ' -logFile "' + $logPath + '"'
$process = Start-Process -FilePath $UnityEditor -ArgumentList $arguments -WindowStyle Hidden -PassThru
[IO.File]::WriteAllText([IO.Path]::Combine($validationRoot, 'process-id.txt'), $process.Id.ToString())
Write-Output ('PID=' + $process.Id)
Write-Output ('LOG=' + $logPath)
Write-Output ('RESULTS=' + [IO.Path]::Combine($validationProject, 'Results'))
