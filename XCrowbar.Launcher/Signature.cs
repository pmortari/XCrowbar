using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace XCrowbar;

// Xbox library folders may be writable. Only start a verified Microsoft helper directly.
public static class Signature
{
    [StructLayout(LayoutKind.Sequential)]
    struct FileInfoNative { public uint Size; public IntPtr Path, File, Subject; }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustData
    {
        public uint Size;
        public IntPtr Policy, Client;
        public uint UI, Revocation, Choice;
        public IntPtr Info;
        public uint Action;
        public IntPtr State, Url;
        public uint Flags, Context;
        public IntPtr Settings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    static extern int WinVerifyTrust(IntPtr window, ref Guid policy, ref TrustData data);
        
    public static bool Trusted(string path)
    {
        var file = new FileInfoNative { Size = (uint)Marshal.SizeOf<FileInfoNative>(), Path = Marshal.StringToCoTaskMemUni(path) };
        var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), UI = 2, Choice = 1,
            Info = Marshal.AllocHGlobal((int)file.Size), Flags = 0x1000 };
        try
        {
            Marshal.StructureToPtr(file, data.Info, false);
            var policy = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            if (WinVerifyTrust(new IntPtr(-1), ref policy, ref data) != 0) return false;
            // The loader APIs for standalone certificates cannot read a signed PE file.
#pragma warning disable SYSLIB0057
            using var cert = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return cert.Subject.Contains("O=Microsoft Corporation,", StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
        finally { Marshal.FreeCoTaskMem(file.Path); Marshal.FreeHGlobal(data.Info); }
    }
}
