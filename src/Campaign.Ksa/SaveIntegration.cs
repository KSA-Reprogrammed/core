using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using Campaign.Core;
using HarmonyLib;
using KSA;

namespace Campaign.Ksa;

/// <summary>
/// Stores the campaign inside the game's own <c>universe.xml</c>, as one namespaced element the game
/// ignores. There is no sidecar and no "latest state" file: every native save carries exactly the campaign
/// snapshot frozen with it, so quickload, save-as and restart all restore a matching pair.
/// <para>
/// A save without the element (made without the mod) loads normally with no campaign, and is saved back
/// without one. A save whose element cannot be read is refused before the game replaces the current
/// world, and the file is left byte-for-byte as it was.
/// </para>
/// </summary>
internal static class SaveIntegration
{
    internal static readonly XName Element = XName.Get("Campaign", "urn:ksa-science-campaign:1");
    private static readonly XNamespace PrototypeNamespace = "urn:ksa-science-mvp:save:1";

    /// <summary>The campaign half of a native snapshot; <c>Save</c> is null for a universe without a campaign.</summary>
    private sealed record Payload(CampaignSave? Save, XElement? Reentry = null);
    private static readonly ConditionalWeakTable<UniverseData, Payload> Payloads = [];

    /// <summary>Why the last save or load was refused; empty after a success. Shown in the campaign window.</summary>
    internal static string Error { get; private set; } = "";
    internal static event Action<string, object>? Reported;

    internal static void Install(Harmony harmony)
    {
        // A star system made, at start or swapped in in play, starts a new campaign; a save loaded into it brings its own.
        harmony.Patch(AccessTools.Method(typeof(Universe), nameof(Universe.CreateSystem)),
            postfix: new HarmonyMethod(typeof(SaveIntegration), nameof(AfterNewSystem)));
        harmony.Patch(AccessTools.Method(typeof(UniverseData), nameof(UniverseData.Create)),
            postfix: new HarmonyMethod(typeof(SaveIntegration), nameof(AfterCreate)));
        harmony.Patch(AccessTools.Method(typeof(UniverseData), nameof(UniverseData.WriteTo), [typeof(DirectoryInfo)]),
            postfix: new HarmonyMethod(typeof(SaveIntegration), nameof(AfterWrite)));
        harmony.Patch(AccessTools.Method(typeof(UniverseData), nameof(UniverseData.LoadFrom), [typeof(UncompressedSave)]),
            prefix: new HarmonyMethod(typeof(SaveIntegration), nameof(BeforeRead)),
            postfix: new HarmonyMethod(typeof(SaveIntegration), nameof(AfterRead)));
        harmony.Patch(AccessTools.Method(typeof(Universe), nameof(Universe.DeserializeSave)),
            prefix: new HarmonyMethod(typeof(SaveIntegration), nameof(BeforeRestore)),
            postfix: new HarmonyMethod(typeof(SaveIntegration), nameof(AfterRestore)));
    }

    /// <summary>Reads the campaign snapshot stored in a save directory, or null when it has none. For tools and diagnostics.</summary>
    internal static CampaignSave? ReadSnapshot(string saveDirectory) => ReadPayload(Path.Combine(saveDirectory, "universe.xml")).Save;

    private static void AfterNewSystem()
    {
        CampaignRuntime.StartNew();
        Launch.Revert.GameReplaced();
        Tyres.Reset();
        Error = "";
    }

    // Freeze the campaign with the native snapshot it belongs to, at the moment the game takes it.
    private static void AfterCreate(UniverseData __result)
    {
        Reentry.Capture(__result);
        var state = CampaignRuntime.State;
        if (state is null) { Payloads.AddOrUpdate(__result, new(null)); return; }
        var frozen = state with { UniverseSeconds = __result.GetElapsedSeconds() };
        Payloads.AddOrUpdate(__result, new(new CampaignSave(Guid.NewGuid(), frozen, PartIdentity.Locate(__result, frozen))));
    }

    private static void AfterWrite(UniverseData __instance, DirectoryInfo directory)
    {
        string path = Path.Combine(directory.FullName, "universe.xml");
        string temporary = path + ".campaign-" + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (!Payloads.TryGetValue(__instance, out var payload))
                throw new SaveException("This native snapshot has no matching campaign snapshot.");
            var reentry = Reentry.ToXml(__instance);
            if (payload.Save is null && reentry is null) return;
            var document = LoadXml(path);
            var root = document.Root ?? throw new SaveException("The native save has no root element.");
            if (payload.Save is not null)
            {
                byte[] bytes = SaveCodec.Encode(payload.Save);
                root.Elements(Element).Remove();
                root.Add(new XElement(Element, new XAttribute("sha256", Convert.ToHexString(SHA256.HashData(bytes))),
                    Convert.ToBase64String(bytes)));
            }
            root.Elements(Reentry.SaveElement).Remove();
            if (reentry is not null) root.Add(reentry);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                document.Save(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            Error = "";
            if (payload.Save is not null)
                Reported?.Invoke("campaign-saved", new { Directory = directory.FullName, payload.Save.GenerationId,
                    payload.Save.State.CampaignId, payload.Save.State.UniverseSeconds });
        }
        catch (Exception e)
        {
            Error = "Campaign not saved: " + e.Message;
            Log.Error(Error);
            throw; // The game's save routine catches this and reports the save as failed, which it is.
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static void BeforeRead(UncompressedSave uncompressedSave, out Payload __state)
    {
        try
        {
            __state = ReadPayload(Path.Combine(uncompressedSave.Directory.FullName, "universe.xml"));
        }
        catch (Exception e)
        {
            Refuse(e, uncompressedSave.Directory.FullName);
            throw; // Still inside the game's read handling: the current world has not been touched.
        }
    }

    private static void AfterRead(UniverseData __result, Payload __state, UncompressedSave uncompressedSave)
    {
        try
        {
            if (__state.Save is { } save)
            {
                if (Math.Abs(__result.GetElapsedSeconds() - save.State.UniverseSeconds) > 1e-6)
                    throw new SaveException("Campaign snapshot is invalid: its time does not match the native save.");
                PartIdentity.Validate(__result, save);
            }
            Payloads.AddOrUpdate(__result, __state);
            Reentry.FromXml(__result, __state.Reentry);
        }
        catch (Exception e)
        {
            Refuse(e, uncompressedSave.Directory.FullName);
            throw;
        }
    }

    private static void BeforeRestore(UniverseData universeData)
    {
        if (!Payloads.TryGetValue(universeData, out _))
            throw new SaveException("Load refused: the campaign snapshot of this save was not validated.");
    }

    private static void AfterRestore(UniverseData universeData)
    {
        Payloads.TryGetValue(universeData, out var payload);
        var save = payload!.Save;
        Tyres.Reset();
        CampaignRuntime.Replace(save?.State);
        Launch.Revert.GameReplaced();
        if (save is not null)
        {
            PartIdentity.Restore(universeData, save);
            // Index the restored parts now, so the very first step after a load is simulated and bounded.
            CampaignRuntime.RefreshEquipment();
            // A save from another version, fitted to the installed content on reading (SaveCodec.Decode): said.
            if (save.Repairs.Count > 0)
            {
                foreach (string repair in save.Repairs) Log.Info("save fitted to this version: " + repair);
                TimedAlert.CreateWarning($"This save was made with another version: {save.Repairs.Count} campaign entries were fitted to this one (the log lists them).", 10);
            }
        }
        Reentry.Restore(universeData);
        Error = "";
        Reported?.Invoke("campaign-restored", new { save?.GenerationId, save?.State.CampaignId,
            UniverseSeconds = Universe.GetElapsedSeconds(), HasCampaign = save is not null });
    }

    private static void Refuse(Exception e, string directory)
    {
        Error = "Load refused: " + e.Message;
        Log.Error(Error);
        TimedAlert.CreateWarning(Error, 10);
        Reported?.Invoke("campaign-load-refused", new { Error, Directory = directory });
    }

    private static Payload ReadPayload(string path)
    {
        var root = LoadXml(path).Root ?? throw new SaveException("The native save has no root element.");
        var reentry = root.Element(Reentry.SaveElement);
        if (root.Elements(PrototypeNamespace + "Campaign").Any())
            throw new SaveException("This save was made by a development prototype of the campaign mod and cannot be read. The save was left untouched.");
        var elements = root.Elements(Element).ToArray();
        if (elements.Length == 0) return new(null, reentry);
        if (elements.Length > 1) throw new SaveException("The save contains more than one campaign snapshot.");
        if (elements[0].Value.Length > SaveCodec.MaximumBytes * 2) throw new SaveException("Campaign snapshot exceeds the size limit.");
        byte[] bytes;
        try { bytes = Convert.FromBase64String(elements[0].Value); }
        catch (FormatException) { throw new SaveException("Campaign snapshot is corrupt (encoding)."); }
        if (!string.Equals((string?)elements[0].Attribute("sha256"), Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
            throw new SaveException("Campaign snapshot is corrupt (checksum mismatch).");
        return new(SaveCodec.Decode(bytes, CampaignRuntime.Content), reentry);
    }

    private static XDocument LoadXml(string path)
    {
        using var reader = XmlReader.Create(path, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 256L * 1024 * 1024
        });
        return XDocument.Load(reader);
    }
}
