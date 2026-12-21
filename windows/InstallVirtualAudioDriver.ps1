param(
    [Parameter(Mandatory = $true)]
    [string]$InfPath,
    [Parameter(Mandatory = $true)]
    [string]$LogPath
)

$ErrorActionPreference = 'Stop'
Start-Transcript -Path $LogPath -Force | Out-Null
try {

$catalogPath = Join-Path (Split-Path -Parent $InfPath) 'virtualaudiodriver.cat'
if (-not (Test-Path -LiteralPath $catalogPath)) {
    throw 'The signed audio driver catalog is missing.'
}

$signature = Get-AuthenticodeSignature -FilePath $catalogPath
if ($signature.Status -ne 'Valid' -or $null -eq $signature.SignerCertificate) {
    throw "Windows could not verify the audio driver signature: $($signature.Status)"
}

$certificatePath = Join-Path $env:TEMP ('ashare-vad-' + [Guid]::NewGuid().ToString('N') + '.cer')
try {
    [System.IO.File]::WriteAllBytes(
        $certificatePath,
        $signature.SignerCertificate.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
    Import-Certificate -FilePath $certificatePath -CertStoreLocation 'Cert:\LocalMachine\TrustedPublisher' | Out-Null
}
finally {
    Remove-Item -LiteralPath $certificatePath -Force -ErrorAction SilentlyContinue
}

$setupApi = @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class AShareAudioSetup
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoData
    {
        public int Size;
        public Guid ClassGuid;
        public int DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid classGuid, IntPtr parent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiCreateDeviceInfo(
        IntPtr set, string name, ref Guid classGuid, string description,
        IntPtr parent, int flags, ref DeviceInfoData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiSetDeviceRegistryProperty(
        IntPtr set, ref DeviceInfoData data, int property, byte[] value, int size);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(int function, IntPtr set, ref DeviceInfoData data);

    [DllImport("newdev.dll", SetLastError = true)]
    private static extern bool DiInstallDevice(
        IntPtr parent, IntPtr set, ref DeviceInfoData data,
        IntPtr driverInfo, int flags, out bool rebootRequired);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    public static void Install()
    {
        Guid mediaClass = new Guid("4d36e96c-e325-11ce-bfc1-08002be10318");
        const int generateId = 1;
        const int hardwareIdProperty = 1;
        const int registerDevice = 0x19;
        IntPtr set = SetupDiCreateDeviceInfoList(ref mediaClass, IntPtr.Zero);
        if (set == new IntPtr(-1))
            throw new InvalidOperationException("Could not create a Windows audio device list: " + Marshal.GetLastWin32Error());

        var data = new DeviceInfoData { Size = Marshal.SizeOf(typeof(DeviceInfoData)) };
        bool registered = false;
        try
        {
            if (!SetupDiCreateDeviceInfo(set, "MEDIA", ref mediaClass, "AShare virtual audio", IntPtr.Zero, generateId, ref data))
                throw new InvalidOperationException("Could not create the virtual audio device: " + Marshal.GetLastWin32Error());

            byte[] hardwareId = Encoding.Unicode.GetBytes("ROOT\\VirtualAudioDriver\0\0");
            if (!SetupDiSetDeviceRegistryProperty(set, ref data, hardwareIdProperty, hardwareId, hardwareId.Length))
                throw new InvalidOperationException("Could not set the audio driver hardware ID: " + Marshal.GetLastWin32Error());

            if (!SetupDiCallClassInstaller(registerDevice, set, ref data))
                throw new InvalidOperationException("Could not register the virtual audio device: " + Marshal.GetLastWin32Error());
            registered = true;

            bool rebootRequired;
            if (!DiInstallDevice(IntPtr.Zero, set, ref data, IntPtr.Zero, 0, out rebootRequired))
                throw new InvalidOperationException("Windows could not install the signed audio driver: " + Marshal.GetLastWin32Error());
            registered = false;
        }
        finally
        {
            if (registered)
                SetupDiCallClassInstaller(5, set, ref data);
            SetupDiDestroyDeviceInfoList(set);
        }
    }
}
'@

Add-Type -TypeDefinition $setupApi
$pnputil = "$env:WINDIR\System32\pnputil.exe"
$existingDevices = & $pnputil /enum-devices /deviceid 'ROOT\VirtualAudioDriver' 2>&1 | Out-String
if ($LASTEXITCODE -ne 0) {
    throw "Windows could not check for an existing virtual audio device. PnPUtil exit code: $LASTEXITCODE"
}
if ($existingDevices -match '(?im)^\s*Instance ID:\s*ROOT\\MEDIA\\') {
    exit 0
}

& $pnputil /add-driver $InfPath /install | Out-Null
[AShareAudioSetup]::Install()

}
finally {
    Stop-Transcript | Out-Null
}
