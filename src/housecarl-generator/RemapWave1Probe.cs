using System.Diagnostics;
using System.Reflection;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using HousecarlCore;

namespace HousecarlGenerator;

/// <summary>
/// COMPACT/MERGE — WAVE 1 mechanism pin (the FIRST, load-bearing unknown the build plan rests on).
///
/// Wave-0 proved <c>mod.RemapLinks(dict)</c> repoints OUTGOING FormLinks (a record's references). The compact build
/// plan §4 step 1 ALSO assumes a way to RENUMBER a record's OWN FormID (move it into the ESL 0x800–0xFFF range) — and
/// that half was NEVER tested. This probe settles, self-contained (synthetic, TEMP, no MO2/Skyrim.esm), exactly:
///   1. Does <c>RemapLinks(dict)</c> change a record's OWN identity, or ONLY its outgoing references?
///   2. Is <c>MajorRecord.FormKey</c> settable (so we can renumber identity directly)? — reflection, no compile dep.
///   3. What mod-/record-level renumber affordances does Mutagen actually expose? — reflect "Remap"/"Duplicate"/"Compact".
///
/// Then it RUNS the candidate that the reflection says exists and reports the on-disk truth after a write+reread:
/// a Weapon A and a FormList L→[A]; renumber A; re-read; report (a) where A's identity landed and (b) where L's entry
/// points. That four-way truth table (identity moved? link moved?) tells us EXACTLY which mechanism compact must use.
///
/// Run: dotnet run --project src/housecarl-generator remap-wave1-mech
/// </summary>
public static class RemapWave1Probe
{
    public static int RunMechanism(string[] args)
    {
        Console.WriteLine("################  COMPACT/MERGE WAVE 1 — renumber-identity mechanism pin  ################");
        Console.WriteLine();

        // ---- 2 + 3: reflection — what does Mutagen expose for renumbering, without a compile dependency? ----
        var weapT = typeof(Weapon);
        var fkProp = weapT.GetProperty("FormKey");
        Console.WriteLine("REFLECTION:");
        Console.WriteLine($"   Weapon.FormKey  CanRead={fkProp?.CanRead} CanWrite={fkProp?.CanWrite} setter={(fkProp?.SetMethod is { } sm ? (sm.IsPublic ? "public" : "non-public") : "<none>")}");

        var modT = typeof(SkyrimMod);
        foreach (var needle in new[] { "Remap", "Duplicate", "Compact", "FormID", "FormKey" })
        {
            var ms = modT.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name.Contains(needle, StringComparison.OrdinalIgnoreCase))
                .Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))})")
                .Distinct().ToList();
            if (ms.Count > 0) Console.WriteLine($"   SkyrimMod methods ~ '{needle}': {string.Join("; ", ms)}");
        }
        foreach (var needle in new[] { "Remap", "Duplicate" })
        {
            var ms = weapT.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name.Contains(needle, StringComparison.OrdinalIgnoreCase))
                .Select(m => $"{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))})")
                .Distinct().ToList();
            if (ms.Count > 0) Console.WriteLine($"   Weapon methods ~ '{needle}': {string.Join("; ", ms)}");
        }
        Console.WriteLine();

        var tmpDir = Path.Combine(Path.GetTempPath(), "hc-remap-wave1-mech");
        if (Directory.Exists(tmpDir)) { try { Directory.Delete(tmpDir, true); } catch { } }
        Directory.CreateDirectory(tmpDir);

        var donorKey = new ModKey("HcRemapDonor", ModType.Plugin);
        var aOld = new FormKey(donorKey, 0x800);
        var aNew = new FormKey(donorKey, 0x900);
        var lKey = new FormKey(donorKey, 0x801);

        // ---- Experiment 1: RemapLinks alone — does it touch identity, or only the FormList's outgoing link? ----
        Console.WriteLine("EXPERIMENT 1 — mod.RemapLinks({A_old -> A_new}) ALONE:");
        RunRenumberExperiment(tmpDir, "remaplinks", donorKey, aOld, aNew, lKey,
            mod => mod.RemapLinks(new Dictionary<FormKey, FormKey> { [aOld] = aNew }));

        // ---- Experiment 2: set the record's FormKey directly (if reflection said it's writable). ----
        if (fkProp?.CanWrite == true)
        {
            Console.WriteLine("EXPERIMENT 2 — set A.FormKey = A_new directly (no RemapLinks):");
            RunRenumberExperiment(tmpDir, "setformkey", donorKey, aOld, aNew, lKey,
                mod => { foreach (var w in mod.Weapons.Where(w => w.FormKey == aOld)) fkProp.SetValue(w, aNew); });

            Console.WriteLine("EXPERIMENT 3 — set A.FormKey = A_new  AND  RemapLinks (the plan §4 step1+step2 combo):");
            RunRenumberExperiment(tmpDir, "both", donorKey, aOld, aNew, lKey,
                mod =>
                {
                    foreach (var w in mod.Weapons.Where(w => w.FormKey == aOld)) fkProp.SetValue(w, aNew);
                    mod.RemapLinks(new Dictionary<FormKey, FormKey> { [aOld] = aNew });
                });
        }
        else Console.WriteLine("EXPERIMENT 2/3 — SKIPPED: Weapon.FormKey is not writable (compact must renumber some other way).");

        Console.WriteLine();

        // ---- 4: in-memory GROUP CONSISTENCY after a FormKey-set. The group is a FormKey-keyed cache; if setting the
        //         record's FormKey does NOT re-key the cache, the group is internally inconsistent (record says new,
        //         cache still keyed by old) — a silent-corruption risk RemapEngine must not build on. ----
        if (fkProp?.CanWrite == true)
        {
            Console.WriteLine("GROUP CONSISTENCY — after setting A.FormKey = A_new in memory (no write):");
            var mod = new SkyrimMod(donorKey, SkyrimRelease.SkyrimSE);
            mod.Weapons.Add(new Weapon(aOld, SkyrimRelease.SkyrimSE) { EditorID = "HcRemapWeapA" });
            var grp = mod.Weapons;
            bool hadOld = grp.ContainsKey(aOld);
            fkProp.SetValue(grp.First(), aNew);
            bool hasOldKey = grp.ContainsKey(aOld), hasNewKey = grp.ContainsKey(aNew);
            FormKey? lookupOld = grp.TryGetValue(aOld, out var ro) ? ro.FormKey : (FormKey?)null;
            FormKey? lookupNew = grp.TryGetValue(aNew, out var rn) ? rn.FormKey : (FormKey?)null;
            var enumKeys = grp.Select(w => w.FormKey).ToList();
            Console.WriteLine($"   before: ContainsKey(old)={hadOld}");
            Console.WriteLine($"   after : ContainsKey(old)={hasOldKey}  ContainsKey(new)={hasNewKey}  enumerated record FormKeys=[{string.Join(",", enumKeys)}]");
            Console.WriteLine($"   after : TryGetValue(old)->{lookupOld?.ToString() ?? "<none>"}   TryGetValue(new)->{lookupNew?.ToString() ?? "<none>"}");
            bool consistent = !hasOldKey && hasNewKey && lookupNew == aNew && lookupOld is null;
            Console.WriteLine($"   => group re-keyed consistently to A_new? {consistent}  {(consistent ? "" : "(!!) cache key did NOT follow the record — RemapEngine must re-key explicitly")}");
        }
        Console.WriteLine();

        // ---- 5: is there a PUBLIC Mutagen renumber/duplicate affordance (vs the non-public FormKey setter)? Scan the
        //         Mutagen assemblies' static classes for Duplicate/DeepCopy extensions taking a record (the OverrideMethod
        //         finder pattern), and check the record interfaces' own members. ----
        Console.WriteLine("PUBLIC RENUMBER/DUPLICATE AFFORDANCES (Mutagen static extensions + interface members):");
        var hits = new List<string>();
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies().Where(a => (a.GetName().Name ?? "").StartsWith("Mutagen")))
        {
            Type[] types; try { types = asm.GetTypes(); } catch { continue; }
            foreach (var t in types.Where(t => t is { IsAbstract: true, IsSealed: true, IsPublic: true })) // static classes
                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                    if ((m.Name is "Duplicate" or "DeepCopy" || m.Name.StartsWith("Duplicate"))
                        && m.GetParameters().Length >= 1
                        && typeof(IMajorRecordGetter).IsAssignableFrom(m.GetParameters()[0].ParameterType))
                        hits.Add($"{t.Name}.{m.Name}({string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name))})");
        }
        foreach (var h in hits.Distinct().Take(20)) Console.WriteLine($"   {h}");
        if (hits.Count == 0) Console.WriteLine("   (none found — no public Duplicate(record,...) extension; renumber-in-place via the FormKey setter is the path)");
        Console.WriteLine();

        // ---- 6: THE CHOSEN MECHANISM — copy records into a FRESH mod under chosen keys via the PUBLIC Duplicate(key),
        //         then RemapLinks. This is what RemapEngine will do (no non-public setter, no group corruption, no
        //         collisions since the target starts empty). Renumber A 0x800->0x900 AND L 0x801->0x901; L->[A] must
        //         repoint to 0x900. Assert: identities at new keys, group consistent (ContainsKey new / not old), link repointed. ----
        Console.WriteLine("CHOSEN MECHANISM — Duplicate(record, newKey) into a fresh mod + RemapLinks:");
        try
        {
            string path = Path.Combine(tmpDir, "chosen", donorKey.FileName.String);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var lOld = lKey;                       // 0x801
            var lNew = new FormKey(donorKey, 0x901);
            var dict = new Dictionary<FormKey, FormKey> { [aOld] = aNew, [lOld] = lNew };

            // source
            var src = new SkyrimMod(donorKey, SkyrimRelease.SkyrimSE);
            src.Weapons.Add(new Weapon(aOld, SkyrimRelease.SkyrimSE) { EditorID = "HcRemapWeapA" });
            var srcL = new FormList(lOld, SkyrimRelease.SkyrimSE) { EditorID = "HcRemapList" };
            srcL.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(aOld));
            src.FormLists.Add(srcL);

            // fresh target, same ModKey; Duplicate each originating record under its NEW key, place in its group.
            var tgt = new SkyrimMod(donorKey, SkyrimRelease.SkyrimSE);
            tgt.Weapons.Add((Weapon)src.Weapons.First().Duplicate(aNew));
            tgt.FormLists.Add((FormList)src.FormLists.First().Duplicate(lNew));
            if (tgt.ModHeader.Stats.NextFormID < 0x800) tgt.ModHeader.Stats.NextFormID = 0x800;
            tgt.RemapLinks(dict);

            bool memOk = tgt.Weapons.ContainsKey(aNew) && !tgt.Weapons.ContainsKey(aOld)
                       && tgt.FormLists.ContainsKey(lNew) && !tgt.FormLists.ContainsKey(lOld);

            tgt.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoNextFormIDProcessing().Write();
            using var rb = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
            var weapKeys = rb.Weapons.Select(w => w.FormKey).ToList();
            var listKeys = rb.FormLists.Select(l => l.FormKey).ToList();
            var listEntry = rb.FormLists.First().Items.FirstOrDefault()?.FormKey;
            bool diskOk = weapKeys.SequenceEqual(new[] { aNew }) && listKeys.SequenceEqual(new[] { lNew }) && listEntry == aNew;
            Console.WriteLine($"   in-memory group consistent (new keys, not old)? {memOk}");
            Console.WriteLine($"   on-disk weapons=[{string.Join(",", weapKeys)}] formlists=[{string.Join(",", listKeys)}] list entry -> {listEntry}");
            Console.WriteLine($"   => CHOSEN MECHANISM correct? {memOk && diskOk}");
        }
        catch (Exception ex) { Console.WriteLine($"   THREW {ex.GetType().Name}: {ex.Message}"); }
        Console.WriteLine();

        Console.WriteLine("=== remap-wave1-mech: DONE — read the identity/link truth table above ===");
        try { Directory.Delete(tmpDir, true); } catch { }
        return 0;
    }

    /// <summary>Build Donor.esp = {Weapon A@aOld, FormList L@lKey -> [A]}, apply <paramref name="renumber"/>, write,
    /// re-read, and print the on-disk truth: where A's identity landed + where L's entry points.</summary>
    static void RunRenumberExperiment(string tmpDir, string tag, ModKey donorKey, FormKey aOld, FormKey aNew, FormKey lKey,
        Action<SkyrimMod> renumber)
    {
        string path = Path.Combine(tmpDir, tag, donorKey.FileName.String);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            var mod = new SkyrimMod(donorKey, SkyrimRelease.SkyrimSE);
            mod.Weapons.Add(new Weapon(aOld, SkyrimRelease.SkyrimSE) { EditorID = "HcRemapWeapA" });
            var flst = new FormList(lKey, SkyrimRelease.SkyrimSE) { EditorID = "HcRemapList" };
            flst.Items.Add(new FormLink<ISkyrimMajorRecordGetter>(aOld));
            mod.FormLists.Add(flst);
            if (mod.ModHeader.Stats.NextFormID < 0x800) mod.ModHeader.Stats.NextFormID = 0x800;

            renumber(mod);

            mod.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoNextFormIDProcessing().Write();

            using var rb = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
            var weapKeys = rb.Weapons.Select(w => w.FormKey).ToList();
            var listEntry = rb.FormLists.First().Items.FirstOrDefault()?.FormKey;
            bool identityMoved = weapKeys.Contains(aNew) && !weapKeys.Contains(aOld);
            bool linkMoved = listEntry == aNew;
            Console.WriteLine($"   [{tag}] weapon identities=[{string.Join(",", weapKeys)}]  list entry -> {listEntry}");
            Console.WriteLine($"   [{tag}] => identity moved to A_new? {identityMoved}   link moved to A_new? {linkMoved}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"   [{tag}] THREW {ex.GetType().Name}: {ex.Message}");
        }
    }
}
