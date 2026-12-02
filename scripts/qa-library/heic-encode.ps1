# T07: turns the generator's JPEG stills into HEIC with Windows' own encoder (HEIF Image Extensions), which Magick.NET
# does not have. Windows PowerShell 5.1 only (WinRT). Reads the queue the generator wrote (source|destination|taken),
# takes every -Shards-th line starting at -Shard, writes the HEIC with its date, gives it the photo's file times and
# deletes the JPEG source. Synthetic pictures only.
param(
    [Parameter(Mandatory = $true)] [string] $Queue,
    [int] $Shard = 0,
    [int] $Shards = 1
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Runtime.WindowsRuntime
[Windows.Storage.StorageFile, Windows.Storage, ContentType = WindowsRuntime] | Out-Null
[Windows.Graphics.Imaging.BitmapDecoder, Windows.Graphics.Imaging, ContentType = WindowsRuntime] | Out-Null
$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
$asTaskAction = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' })[0]
function Await($operation, [Type] $type) { $task = $asTask.MakeGenericMethod($type).Invoke($null, @($operation)); $task.Wait() | Out-Null; $task.Result }
function AwaitAction($operation) { $task = $asTaskAction.Invoke($null, @($operation)); $task.Wait() | Out-Null }

$lines = [System.IO.File]::ReadAllLines($Queue, [System.Text.Encoding]::UTF8)
$done = 0
$dated = 0
$placed = 0
for ($index = $Shard; $index -lt $lines.Length; $index += $Shards) {
    $parts = $lines[$index].Split('|')
    if ($parts.Length -lt 3 -or -not (Test-Path -LiteralPath $parts[0])) { continue }
    $source, $destination, $taken = $parts[0], $parts[1], $parts[2]
    # T200: the place, when the photo has one ("latitude,longitude").
    $place = if ($parts.Length -ge 4) { $parts[3].Split(',') | ForEach-Object { [double]::Parse($_, [Globalization.CultureInfo]::InvariantCulture) } } else { $null }
    $inFile = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync($source)) ([Windows.Storage.StorageFile])
    $inStream = Await ($inFile.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
    $decoder = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($inStream)) ([Windows.Graphics.Imaging.BitmapDecoder])
    $bitmap = Await ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
    $folder = Await ([Windows.Storage.StorageFolder]::GetFolderFromPathAsync([System.IO.Path]::GetDirectoryName($destination))) ([Windows.Storage.StorageFolder])
    $outFile = Await ($folder.CreateFileAsync([System.IO.Path]::GetFileName($destination), [Windows.Storage.CreationCollisionOption]::ReplaceExisting)) ([Windows.Storage.StorageFile])
    $outStream = Await ($outFile.OpenAsync([Windows.Storage.FileAccessMode]::ReadWrite)) ([Windows.Storage.Streams.IRandomAccessStream])
    $encoder = Await ([Windows.Graphics.Imaging.BitmapEncoder]::CreateAsync([Windows.Graphics.Imaging.BitmapEncoder]::HeifEncoderId, $outStream)) ([Windows.Graphics.Imaging.BitmapEncoder])
    $encoder.SetSoftwareBitmap($bitmap)
    $when = [DateTimeOffset]::Parse($taken, [Globalization.CultureInfo]::InvariantCulture)
    try {
        $properties = New-Object 'System.Collections.Generic.Dictionary[string,Windows.Graphics.Imaging.BitmapTypedValue]'
        $properties.Add("System.Photo.DateTaken", (New-Object Windows.Graphics.Imaging.BitmapTypedValue($when, [Windows.Foundation.PropertyType]::DateTime)))
        $properties.Add("System.Photo.CameraManufacturer", (New-Object Windows.Graphics.Imaging.BitmapTypedValue("Apple", [Windows.Foundation.PropertyType]::String)))
        AwaitAction ($encoder.BitmapProperties.SetPropertiesAsync($properties))
        $dated++
    } catch {
        # Without a date the photo is dated by its file time, as Pearl does for any photo without EXIF.
    }
    if ($place) {
        try {
            function Dms([double] $value) {
                $v = [Math]::Abs($value); $d = [Math]::Floor($v); $m = [Math]::Floor(($v - $d) * 60); $s = (($v - $d) * 60 - $m) * 60
                return [double[]]@($d, $m, [Math]::Round($s, 2))
            }
            $gps = New-Object 'System.Collections.Generic.Dictionary[string,Windows.Graphics.Imaging.BitmapTypedValue]'
            $gps.Add("System.GPS.LatitudeRef", (New-Object Windows.Graphics.Imaging.BitmapTypedValue($(if ($place[0] -lt 0) { "S" } else { "N" }), [Windows.Foundation.PropertyType]::String)))
            $gps.Add("System.GPS.Latitude", (New-Object Windows.Graphics.Imaging.BitmapTypedValue((Dms $place[0]), [Windows.Foundation.PropertyType]::DoubleArray)))
            $gps.Add("System.GPS.LongitudeRef", (New-Object Windows.Graphics.Imaging.BitmapTypedValue($(if ($place[1] -lt 0) { "W" } else { "E" }), [Windows.Foundation.PropertyType]::String)))
            $gps.Add("System.GPS.Longitude", (New-Object Windows.Graphics.Imaging.BitmapTypedValue((Dms $place[1]), [Windows.Foundation.PropertyType]::DoubleArray)))
            AwaitAction ($encoder.BitmapProperties.SetPropertiesAsync($gps))
            $placed++
        } catch {
            # A Windows without this property: the HEIC goes without its place.
        }
    }
    AwaitAction ($encoder.FlushAsync())
    $outStream.Dispose()
    $inStream.Dispose()
    [System.IO.File]::SetCreationTimeUtc($destination, $when.UtcDateTime)
    [System.IO.File]::SetLastWriteTimeUtc($destination, $when.UtcDateTime)
    [System.IO.File]::Delete($source)
    $done++
}
Write-Output "shard $Shard of ${Shards}: $done HEIC written, $dated with a date in the file, $placed with a place"
