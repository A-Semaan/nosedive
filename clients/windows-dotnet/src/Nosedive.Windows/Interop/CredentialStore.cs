using System.Runtime.InteropServices;
using System.Text;
using global::Windows.Win32;
using global::Windows.Win32.Security.Credentials;

namespace Nosedive.Windows.Security;

/// <summary>
/// API keys in Windows Credential Manager (generic credentials, per user, encrypted by
/// Windows with DPAPI). Target names: <c>Nosedive/&lt;vendor&gt;</c>. Keys never touch disk
/// in plain text and never appear in logs or settings.
/// </summary>
internal static unsafe class CredentialStore
{
    private const string Prefix = "Nosedive/";

    public static string TargetFor(string vendor) => Prefix + vendor;

    public static void Save(string vendor, string secret)
    {
        var blob = Encoding.Unicode.GetBytes(secret);
        fixed (char* target = TargetFor(vendor))
        fixed (char* user = "Nosedive")
        fixed (byte* data = blob)
        {
            var cred = new CREDENTIALW
            {
                Type = CRED_TYPE.CRED_TYPE_GENERIC,
                TargetName = target,
                UserName = user,
                CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = data,
                Persist = CRED_PERSIST.CRED_PERSIST_LOCAL_MACHINE,
            };
            if (!PInvoke.CredWrite(&cred, 0))
            {
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not save the key in Windows Credential Manager");
            }
        }

        Array.Clear(blob);
    }

    public static string? Read(string vendor)
    {
        CREDENTIALW* cred;
        fixed (char* target = TargetFor(vendor))
        {
            if (!PInvoke.CredRead(target, CRED_TYPE.CRED_TYPE_GENERIC, 0, &cred))
            {
                return null;
            }
        }

        try
        {
            return cred->CredentialBlobSize == 0
                ? null
                : new string((char*)cred->CredentialBlob, 0, (int)cred->CredentialBlobSize / 2);
        }
        finally
        {
            PInvoke.CredFree(cred);
        }
    }

    public static bool Exists(string vendor) => Read(vendor) is not null;

    public static void Delete(string vendor) => PInvoke.CredDelete(TargetFor(vendor), CRED_TYPE.CRED_TYPE_GENERIC);
}
