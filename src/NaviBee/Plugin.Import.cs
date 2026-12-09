using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    public partial class Plugin
    {
        private static int _isImportActive;

        public static List<SubsonicSong> FilterMissingImportSongs(
            IReadOnlyList<SubsonicSong> catalogSongs,
            LocalLibraryLinker linker,
            ISet<string> existingVirtualUrls,
            bool skipDuplicates,
            out int skippedLocal,
            out int skippedAlreadyImported)
        {
            skippedLocal = 0;
            skippedAlreadyImported = 0;
            var toImport = new List<SubsonicSong>();
            if (catalogSongs == null || catalogSongs.Count == 0)
                return toImport;

            for (int i = 0; i < catalogSongs.Count; i++)
            {
                var s = catalogSongs[i];
                if (s == null) continue;

                if (skipDuplicates)
                {
                    if (linker != null && !string.IsNullOrEmpty(s.Id) && linker.IsSongLinkedToLocal(s.Id))
                    {
                        skippedLocal++;
                        continue;
                    }
                    string rel = !string.IsNullOrEmpty(s.CachedRelativePath) ? s.CachedRelativePath : SubsonicUrlHelper.BuildRelativePath(s);
                    string url = "Navidrome:\\" + rel;
                    if (existingVirtualUrls != null && existingVirtualUrls.Contains(url))
                    {
                        skippedAlreadyImported++;
                        continue;
                    }
                }

                toImport.Add(s);
            }
            return toImport;
        }

        private void ImportAllToLibrary(bool requireConfirmation = false)
        {
            if (Api.Library_AddFileToLibrary == null) return;

            if (requireConfirmation)
            {
                bool skipDupesPrompt = Settings == null || Settings.SkipDuplicatesOnImport;
                string dupeNote = skipDupesPrompt
                    ? "Tracks already linked to local files or already imported will be skipped."
                    : "Duplicate skipping is currently disabled in settings.";
                if (!AskUiConfirmation(
                    $"Import missing Navidrome tracks into your MusicBee Music Library?\n\n{dupeNote}",
                    "Import Missing Navidrome Tracks"))
                {
                    return;
                }
            }

            if (Interlocked.CompareExchange(ref _isImportActive, 1, 0) != 0)
            {
                ShowUiMessage("Importing Navidrome tracks is already in progress.", "Navidrome Import", MessageBoxIcon.Information);
                return;
            }

            var ct = ShutdownToken;
            Task.Run(() =>
            {
                try
                {
                    var songs = NavidromeCatalog.Instance.GetAllSongs();
                    if (songs.Count == 0)
                    {
                        ShowUiMessage("Please ensure the Navidrome catalog is synced before importing.",
                            "Navidrome Import", MessageBoxIcon.Information);
                        return;
                    }

                    bool skipDupes = Settings == null || Settings.SkipDuplicatesOnImport;
                    if (skipDupes && (Settings == null || Settings.LinkLocalLibraryTracks))
                    {
                        Api.MB_SetBackgroundTaskMessage?.Invoke("Navidrome: Matching existing local library tracks to prevent duplicates...");
                        LinkLocalLibraryInternal(allowEmbedPid: Settings?.EmbedNavidromeIdInLocalTag ?? true, ct);
                        if (ct.IsCancellationRequested) return;
                    }

                    var existingVirtual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (skipDupes)
                    {
                        foreach (var f in QueryLibraryVirtualNavidromeFiles())
                            existingVirtual.Add(f);
                    }

                    var missingSongs = FilterMissingImportSongs(
                        songs,
                        LocalLibraryLinker.Instance,
                        existingVirtual,
                        skipDupes,
                        out int skippedLocal,
                        out int skippedExisting);

                    int total = missingSongs.Count;
                    int added = 0;
                    int failed = 0;

                    for (int i = 0; i < total; i++)
                    {
                        if (ct.IsCancellationRequested) return;
                        var s = missingSongs[i];
                        string rel = !string.IsNullOrEmpty(s.CachedRelativePath) ? s.CachedRelativePath : SubsonicUrlHelper.BuildRelativePath(s);
                        string url = "Navidrome:\\" + rel;
                        string addedUrl = Api.Library_AddFileToLibrary(url, LibraryCategory.Music);
                        if (!string.IsNullOrEmpty(addedUrl))
                            added++;
                        else
                            failed++;

                        int processed = i + 1;
                        if (processed % 200 == 0 || processed == total)
                            Api.MB_SetBackgroundTaskMessage?.Invoke($"Navidrome: Importing missing tracks ({processed:N0} / {total:N0})...");
                    }

                    if (ct.IsCancellationRequested) return;

                    if (Settings == null || Settings.SyncServerStarsToLibrary || Settings.SyncPlayCountsToLibrary)
                        SyncStateToMusicBeeLibraryCore(pushLocalRatingsToServer: false, ct);

                    Api.MB_RefreshPanels?.Invoke();
                    if (added > 0)
                        ForceCacheAndLinkAllArtwork(false);

                    string failedNote = failed > 0 ? $", {failed:N0} failed" : "";
                    string summary = added > 0
                        ? $"Navidrome: Imported {added:N0} missing tracks (skipped {skippedLocal:N0} linked local, {skippedExisting:N0} already imported{failedNote})."
                        : $"Navidrome: No missing tracks to import ({skippedLocal:N0} already linked to local library, {skippedExisting:N0} already imported{failedNote}).";
                    Api.MB_SetBackgroundTaskMessage?.Invoke(summary);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        string err = $"Navidrome import error: {FriendlyErrors.FormatException(ex)}";
                        Api.MB_SetBackgroundTaskMessage?.Invoke(err);
                        ShowUiMessage(err, "Navidrome Import", MessageBoxIcon.Warning);
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _isImportActive, 0);
                }
            }, ct);
        }
    }
}
