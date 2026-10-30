using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DSCollection.Core.Games.Dsr;
using DSCollection.Core.Migration;
using DSCollection.Core.Model;
using DSCollection.Launcher.Model.OneCharacter;

namespace DSCollection.Launcher.Model.Tests.OneCharacter;

/// <summary>
/// A test stand-in for Core's slot provisioners: clones one existing, young slot of the same save into the first empty slot
/// after the highest occupied one, as the research found works structurally (provision-dsr.md "clone HAVAL into slot 6";
/// provision-ds2.md 3.1 "copy slot 3 into slot 5"). It does only the minimum the readers and writers need:
///  - DSR: the slot entry, the occupied flag (USER_DATA010 +0xB4+n-1) and the 400-byte load-menu record (+0xC4+400(n-1));
///    NOT the serial, stamp or last-played edits the real provisioner makes (provision-dsr.md (a));
///  - DS2: the character entry, the world entry and both 0x1F0-byte title records (000 +0x380, 022 +0x34);
///  - DS3: refused (the character is created in the game).
/// Every changed entry is re-encrypted with its own IV and gets a new MD5, as the writers do. Never writes its input.
/// Whether the game loads such a slot is the research's in-game check, not something these tests show.
/// </summary>
public sealed class CloneProvisioner : ISlotProvisioner
{
    /// <summary>Source slot per game (reader numbering). Michael's young slots: DSR 5 HAVAL (11 s), DS2 3 "test" (10 min).</summary>
    public Dictionary<Game, int> Source { get; init; } = new() { [Game.Dsr] = 5, [Game.Ds2] = 3 };

    /// <summary>Called on the output before it is returned (tests use it to break the result on purpose).</summary>
    public Action<Game, byte[], Dictionary<string, (int Off, int Size)>>? Tamper { get; init; }

    public int Calls { get; private set; }

    public bool Supports(Game game) => Source.ContainsKey(game);

    public ProvisionResult Provision(ProvisionRequest request)
    {
        Calls++;
        var game = request.Game;
        if (!Source.TryGetValue(game, out int src)) return ProvisionResult.Refused($"no template for {game}");
        var chars = MigrationSaves.Read(game, request.InputPath);
        if (chars.All(c => c.Slot != src)) return ProvisionResult.Refused($"template slot {src} is empty");
        int highest = chars.Max(c => c.Slot);
        int dst = Enumerable.Range(highest + 1, 10 - highest).FirstOrDefault(s => chars.All(c => c.Slot != s));
        if (dst == 0) return ProvisionResult.Refused("no empty slot after the last character");

        byte[] raw = File.ReadAllBytes(request.InputPath);
        var entries = Bnd4.Entries(raw);
        byte[] key = game == Game.Dsr ? DsrSaveCrypto.GetKey() : SoulsFormats.Cryptography.SL2Decryptor.GetScholarSaveKey();
        var changed = new List<string>();

        void CopyEntry(string from, string to)
        {
            Bnd4.Put(raw, entries[to], key, Bnd4.Get(raw, entries[from], key));
            changed.Add(to);
        }

        void EditEntry(string name, Action<byte[]> edit)
        {
            var plain = Bnd4.Get(raw, entries[name], key);
            edit(plain);
            Bnd4.Put(raw, entries[name], key, plain);
            changed.Add(name);
        }

        if (game == Game.Dsr)
        {
            CopyEntry($"USER_DATA{src - 1:000}", $"USER_DATA{dst - 1:000}");
            EditEntry("USER_DATA010", p =>
            {
                p[0xB4 + dst - 1] = 1;
                Array.Copy(p, 0xC4 + 400 * (src - 1), p, 0xC4 + 400 * (dst - 1), 400);
            });
        }
        else
        {
            CopyEntry($"USER_DATA{src:000}", $"USER_DATA{dst:000}");
            CopyEntry($"USER_DATA{10 + src:000}", $"USER_DATA{10 + dst:000}");
            EditEntry("USER_DATA000", p => Array.Copy(p, 0x380 + 0x1F0 * (src - 1), p, 0x380 + 0x1F0 * (dst - 1), 0x1F0));
            EditEntry("USER_DATA022", p => Array.Copy(p, 0x34 + 0x1F0 * (src - 1), p, 0x34 + 0x1F0 * (dst - 1), 0x1F0));
        }
        Tamper?.Invoke(game, raw, entries);
        File.WriteAllBytes(request.OutputPath, raw);
        return new ProvisionResult(true, dst, changed, $"test clone of slot {src} '{chars.Single(c => c.Slot == src).Name}'",
            [$"PASS cloned slot {src} into slot {dst}"], [], []);
    }
}

/// <summary>BND4 entry access for the test provisioner (layout: SaveVerifier.Container, docs/research/save-*.md).</summary>
public static class Bnd4
{
    public static Dictionary<string, (int Off, int Size)> Entries(byte[] b)
    {
        int n = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(0x0C));
        var d = new Dictionary<string, (int, int)>();
        for (int i = 0; i < n; i++)
        {
            int h = 0x40 + 0x20 * i;
            int size = (int)BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(h + 8));
            int off = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(h + 0x10));
            int nameOff = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(h + 0x14));
            int e = nameOff;
            while (b[e] != 0 || b[e + 1] != 0) e += 2;
            d[Encoding.Unicode.GetString(b, nameOff, e - nameOff)] = (off, size);
        }
        return d;
    }

    public static byte[] Get(byte[] raw, (int Off, int Size) e, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(raw.AsSpan(e.Off + 32, e.Size - 32), raw.AsSpan(e.Off + 16, 16), PaddingMode.None);
    }

    public static void Put(byte[] raw, (int Off, int Size) e, byte[] key, byte[] plain)
    {
        if (plain.Length != e.Size - 32) throw new InvalidOperationException("plaintext size changed");
        using var aes = Aes.Create();
        aes.Key = key;
        var ct = aes.EncryptCbc(plain, raw.AsSpan(e.Off + 16, 16), PaddingMode.None);
        ct.CopyTo(raw, e.Off + 32);
        MD5.HashData(raw.AsSpan(e.Off + 16, e.Size - 16)).CopyTo(raw, e.Off);
    }

    /// <summary>Marks a DSR slot as free on the load menu (as deleting it in game does: the occupied flag and the name).</summary>
    public static void DeleteDsrSlot(string path, int slot)
    {
        byte[] raw = File.ReadAllBytes(path);
        var e = Entries(raw)["USER_DATA010"];
        var key = DsrSaveCrypto.GetKey();
        var p = Get(raw, e, key);
        p[0xB4 + slot - 1] = 0;
        Array.Clear(p, 0xC4 + 400 * (slot - 1), 26);
        Put(raw, e, key, p);
        File.WriteAllBytes(path, raw);
    }
}
