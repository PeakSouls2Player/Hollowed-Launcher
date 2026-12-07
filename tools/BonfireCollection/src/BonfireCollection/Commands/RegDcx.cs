using System.Security.Cryptography;
using SoulsFormats;
namespace BonfireCollection.Commands;
/// <summary>reg-dcx FILE...: decrypts DS3 regulations (AES-256-CBC, IV = first 16 bytes) and prints the inner
/// container: DCX type / header bytes, decompressed size.</summary>
public static class RegDcx
{
    static readonly byte[] Key = System.Text.Encoding.ASCII.GetBytes("ds3#jn/8_7(rsY9pg55GFN7VFL#+3n/)");
    public static byte[] Decrypt(byte[] b)
    {
        using var aes = Aes.Create(); aes.Key = Key; aes.IV = b[..16]; aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.None;
        return aes.CreateDecryptor().TransformFinalBlock(b, 16, b.Length - 16);
    }
    public static int Run(string[] args)
    {
        foreach (var p in args[1..])
        {
            var d = Decrypt(File.ReadAllBytes(p));
            string magic = System.Text.Encoding.ASCII.GetString(d, 0, 4);
            Console.WriteLine($"{p}: plain {d.Length} bytes, magic {magic}, head {BitConverter.ToString(d, 0, 48)}");
            if (DCX.Is(d)) { var raw = DCX.Decompress(d, out var info); Console.WriteLine($"  dcx {info.Type}, decompressed {raw.Length}"); }
        }
        return 0;
    }
}
