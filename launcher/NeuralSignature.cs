using System.Runtime.InteropServices;
using System.Text;

namespace RFactor1VR;

// As in GRID2VR's GameExecutable.cs, check the signer of the chain WinVerifyTrust actually validated.
internal static class NeuralSignature
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFile { public uint Size; public string Path; public nint Handle, Subject; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size; public nint Policy, Sip; public uint Ui, Revocation, Choice;
        public nint File; public uint Action; public nint State, Url; public uint Flags, UiContext;
        public nint SignatureSettings;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Signer { public uint Size; public System.Runtime.InteropServices.ComTypes.FILETIME Time; public uint Count; public nint Certificates; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertificate { public uint Size; public nint Certificate; }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern uint WinVerifyTrust(nint window, ref Guid action, ref TrustData data);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperProvDataFromStateData(nint state);
    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperGetProvSignerFromChain(nint data, uint index, bool counterSigner, uint counterIndex);
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CertGetNameStringW(nint certificate, uint type, uint flags, nint parameter, StringBuilder name, uint size);

    internal static string? Warning(FileStream file)
    {
        var info = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = file.Name, Handle = file.SafeFileHandle.DangerousGetHandle() };
        var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), Ui = 2, Choice = 1, Action = 1,
            File = Marshal.AllocHGlobal((int)info.Size), Flags = 0x1000 | 0x10 }; // Offline, no UI or revocation requests.
        Marshal.StructureToPtr(info, data.File, false);
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        try
        {
            var result = WinVerifyTrust(-1, ref action, ref data);
            if (result == 0x80096010) return "The file differs from the signed version (signature hash mismatch).";
            if (result != 0) return $"Windows could not verify the signature (0x{result:X8}).";
            var provider = WTHelperProvDataFromStateData(data.State);
            var pointer = provider == 0 ? 0 : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
            var signer = pointer == 0 ? default : Marshal.PtrToStructure<Signer>(pointer);
            var cert = signer.Count == 0 || signer.Certificates == 0 ? 0 : Marshal.PtrToStructure<ProviderCertificate>(signer.Certificates).Certificate;
            var name = new StringBuilder(256);
            if (cert != 0 && CertGetNameStringW(cert, 4, 0, 0, name, 256) > 0 &&
                name.ToString().Equals("NVIDIA Corporation", StringComparison.OrdinalIgnoreCase)) return null;
            return "The verified signer is not NVIDIA Corporation.";
        }
        finally
        {
            data.Action = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(-1, ref action, ref data);
            Marshal.DestroyStructure<TrustFile>(data.File);
            Marshal.FreeHGlobal(data.File);
        }
    }
}
