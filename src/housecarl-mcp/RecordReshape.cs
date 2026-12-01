using Mutagen.Bethesda.Plugins;

namespace HousecarlMcp;

internal sealed partial class RecordWrites
{
    /// <summary>Create an empty, header-only plugin named exactly <paramref name="pluginName"/> — the primitive for
    /// "plugin Foo.esp needs to exist". The name is never auto-suffixed: a collision refuses loudly (#561).</summary>
    public WritePatchBuilder.CreatePluginOutcome CreatePlugin(string pluginName, bool esl, string? author, string? description)
    {
        if (string.IsNullOrWhiteSpace(pluginName))
            return WritePatchBuilder.CreatePluginOutcome.Fail(
                "patch is required — a header-only plugin has no record to derive a name from, so name it explicitly (e.g. 'Authoria - CraftingCategories').");

        var stem = OutputLocations.PatchStem(pluginName);
        if (string.IsNullOrWhiteSpace(stem))
            return WritePatchBuilder.CreatePluginOutcome.Fail(
                $"patch '{pluginName}' has no usable name once path parts and the plugin extension are stripped — give a plain name like 'MyTrigger'.");

        lock (_host.WriteGate)                                           // one write at a time, resolve through commit
        {
            // The view first: check (a) reads it, and the capture below then carries the built plugin names.
            var view = _host.Resolver.Capture();
            var snapshot = _host.ConfiguredRoots();                       // before the allocation lock, which never wraps an index-lock hold
            var roots = snapshot.Roots;
            if (!Directory.Exists(roots.ModsDir))
                return WritePatchBuilder.CreatePluginOutcome.Fail($"cannot write: ModsDir '{roots.ModsDir}' does not exist. Check HouseCarl:ModsDir.");

            // The basename is load-bearing for a trigger, so a collision is never auto-suffixed — refuse instead.
            // (a) an active plugin already owns this basename — a second one would shadow it (MO2 picks one by mod order).
            foreach (var ext in OutputLocations.PluginExts)              // .esp / .esm / .esl
                if (view.ContainsPlugin(stem + ext))
                    return WritePatchBuilder.CreatePluginOutcome.Fail(
                        $"a plugin named '{stem + ext}' is already active in your load order — a header-only trigger needs a UNIQUE basename (a second one would shadow it, MO2 picking the winner by mod order). Choose a different name.");
            var folder = Path.Combine(roots.ModsDir, OutputLocations.ModFolderName(stem));
            var plugin = stem + ".esp";
            var active = OutputLocations.ActivePluginBasenames(roots, snapshot.BuiltPluginNames);   // before the lock: may build the order
            lock (_output.FolderAllocationGate)                          // the same allocation lock as the other fresh-folder sites
            {
                // (b) a houseCARL mod folder of this exact name already exists — don't overwrite (could clobber a real patch
                //     sharing the name) and don't auto-rename (would break the basename trigger): refuse and point at it.
                if (Directory.Exists(folder))
                    return WritePatchBuilder.CreatePluginOutcome.Fail(
                        $"a houseCARL output folder '{OutputLocations.ModFolderName(stem)}' already exists — houseCARL won't auto-rename a header-only plugin (its exact basename is what makes the trigger resolve). Remove that folder in MO2, or choose a different name.");
                // (c) a plugin of this BASENAME sits somewhere the order is NOT loading — the shadow the fresh patch lanes take (#561).
                if (active.Count > 0 && OutputLocations.ReadCompositionForShadow(roots) is { } comp)
                    foreach (var ext in OutputLocations.PluginExts)       // .esp / .esm / .esl — the basename is what binds
                        if (PatchStemShadow.Find(comp, roots.ModsDir, roots.DataDir, roots.OverwriteDir, stem + ext, active) is { } shadow)
                            return WritePatchBuilder.CreatePluginOutcome.Fail(
                                PatchStemShadow.Refusal(plugin, shadow, "patch", stem + ext,
                                                        "a header-only trigger needs a UNIQUE basename"));

                Directory.CreateDirectory(folder);
                OutputLocations.WriteOwnerMeta(folder, plugin);
            }
            var outPath = Path.Combine(folder, plugin);

            var outcome = WritePatchBuilder.CreatePlugin(outPath, esl, author, description);
            if (!outcome.Success) RemoveFolderCreatedThisCall(outPath);   // a refused create leaves no orphan folder
            return outcome;
        }
    }
}
