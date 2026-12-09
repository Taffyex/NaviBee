using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    public partial class Plugin
    {
        private static readonly object _lifecycleLock = new object();
        private static CancellationTokenSource _shutdownCts = new CancellationTokenSource();
        private static volatile bool _storageReadySent;

        internal static CancellationToken ShutdownToken
        {
            get
            {
                lock (_lifecycleLock)
                {
                    return _shutdownCts != null ? _shutdownCts.Token : CancellationToken.None;
                }
            }
        }

        private static int _authPromptShown;

        internal static void ResetShutdownToken()
        {
            lock (_lifecycleLock)
            {
                try { _shutdownCts?.Dispose(); } catch { }
                _shutdownCts = new CancellationTokenSource();
                _storageReadySent = false;
            }
            Interlocked.Exchange(ref _authPromptShown, 0);
            SetAuthFailed(false);
        }

        internal static void CancelBackgroundWork()
        {
            lock (_lifecycleLock)
            {
                try { _shutdownCts?.Cancel(); } catch { }
            }
            DisposePlaylistDebounceTimers();
            ArtworkCache.Instance.StopPrewarm();
            AudioStreamCache.Instance.StopBackgroundDownloads();
        }

        internal static void PromptOpenSettingsForAuthAsync(string message, string caption, bool oneShot = true)
        {
            if (oneShot && Interlocked.CompareExchange(ref _authPromptShown, 1, 0) != 0)
                return;

            Form owner = GetMainOwnerWindow();
            if (owner == null)
            {
                Api.MB_SetBackgroundTaskMessage?.Invoke($"{caption}: {message}");
                return;
            }

            try
            {
                owner.BeginInvoke((Action)(() =>
                {
                    if (owner.IsDisposed || !owner.IsHandleCreated || ShutdownToken.IsCancellationRequested)
                        return;

                    if (MessageBox.Show(owner, message, caption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1) == DialogResult.Yes)
                        Instance?.Configure(IntPtr.Zero);
                }));
            }
            catch { }
        }

        internal bool EnsureCredentialsOrPrompt(string actionTitle, bool showDialog, Action<string> statusCallback = null)
        {
            if (Settings != null && Settings.HasValidCredentials())
                return true;

            bool unreadable = Settings != null && Settings.IsPasswordUnreadableOnThisMachine();
            string msg = unreadable
                ? "Navidrome password cannot be decrypted on this Windows user/machine. Open Settings to re-enter your password?"
                : "Navidrome server URL or credentials are missing. Open Settings to configure them?";

            statusCallback?.Invoke(msg);
            Api.MB_SetBackgroundTaskMessage?.Invoke($"Navidrome: {msg}");

            if (showDialog)
                PromptOpenSettingsForAuthAsync(msg, actionTitle, oneShot: false);

            return false;
        }

        private void OnPluginStartup()
        {
            // Register the "Navidrome:\" storage device immediately when a local catalog exists so
            // MusicBee does not report "File not found" while the background server ping is in flight.
            if (NavidromeCatalog.Instance.HasData && !_storageReadySent)
            {
                _storageReadySent = true;
                Api.MB_SendNotification?.Invoke(CallbackType.StorageReady);
            }

            if (Settings == null || string.IsNullOrWhiteSpace(Settings.ServerUrl) || string.IsNullOrWhiteSpace(Settings.Username))
            {
                Api.MB_SetBackgroundTaskMessage?.Invoke("Navidrome: Open Plugin Settings to configure server URL and credentials.");
                return;
            }

            if (Settings.IsPasswordUnreadableOnThisMachine())
            {
                SetConnectionReady(false);
                const string msg = "Navidrome password cannot be decrypted on this machine. Open Settings to re-enter it.";
                Api.MB_SetBackgroundTaskMessage?.Invoke(msg);
                PromptOpenSettingsForAuthAsync(msg + "\n\nOpen Settings now?", "Navidrome Credentials", oneShot: true);
                return;
            }

            if (!Settings.HasValidCredentials())
            {
                SetConnectionReady(false);
                const string msg = "Navidrome password is missing. Open Settings to enter your password.";
                Api.MB_SetBackgroundTaskMessage?.Invoke(msg);
                PromptOpenSettingsForAuthAsync(msg + "\n\nOpen Settings now?", "Navidrome Credentials", oneShot: true);
                return;
            }

            StartConnectAndSync(isInitialConfigure: false);
        }

        private void StartConnectAndSync(bool isInitialConfigure)
        {
            CancellationToken ct = ShutdownToken;
            Task.Run(() =>
            {
                try
                {
                    if (ct.IsCancellationRequested) return;

                    var ping = Subsonic.PingWithInfo(out Exception pingErr);
                    if (ct.IsCancellationRequested) return;

                    SetConnectionReady(ping.Ok);
                    if (!ping.Ok)
                    {
                        if (FriendlyErrors.IsAuthError(pingErr))
                        {
                            SetAuthFailed(true);
                            if (NavidromeCatalog.Instance.HasData)
                            {
                                if (!_storageReadySent)
                                {
                                    _storageReadySent = true;
                                    Api.MB_SendNotification?.Invoke(CallbackType.StorageReady);
                                }
                            }
                            else
                            {
                                Api.MB_SendNotification?.Invoke(CallbackType.StorageFailed);
                            }

                            const string authMsg = "Navidrome login failed — open Settings to re-enter password.";
                            Api.MB_SetBackgroundTaskMessage?.Invoke(authMsg);
                            PromptOpenSettingsForAuthAsync(authMsg + "\n\nOpen Settings now?", "Navidrome Login Failed", oneShot: !isInitialConfigure);
                            return;
                        }

                        string reason = FriendlyErrors.FormatException(pingErr ?? Subsonic.LastError);
                        if (NavidromeCatalog.Instance.HasData)
                        {
                            if (!_storageReadySent)
                            {
                                _storageReadySent = true;
                                Api.MB_SendNotification?.Invoke(CallbackType.StorageReady);
                            }
                            Api.MB_SetBackgroundTaskMessage?.Invoke($"Navidrome offline ({reason}): playing from cache.");
                        }
                        else
                        {
                            Api.MB_SendNotification?.Invoke(CallbackType.StorageFailed);
                            Api.MB_SetBackgroundTaskMessage?.Invoke($"Navidrome: {reason}");
                        }
                        return;
                    }

                    SetAuthFailed(false);

                    if (!_storageReadySent || isInitialConfigure)
                    {
                        _storageReadySent = true;
                        Api.MB_SendNotification?.Invoke(CallbackType.StorageReady);
                    }

                    string ver = !string.IsNullOrWhiteSpace(ping.ServerVersion) ? $" ({ping.ServerVersion})" : "";
                    Api.MB_SetBackgroundTaskMessage?.Invoke($"Navidrome connected{ver}: ready for streaming & sync.");
                    WarmPlaylistLookup();
                    if (ct.IsCancellationRequested) return;

                    bool serverChanged = NavidromeCatalog.Instance.IsServerChanged(Subsonic);
                    if (serverChanged)
                    {
                        ResetSyncTracking();
                        PendingSyncQueue.Instance.Clear();
                        LocalLibraryLinker.Instance.Clear(persist: true);
                        PlaylistLinkStore.Instance.Clear();
                        ArtworkCache.Instance.ClearDiskCache();
                        AudioStreamCache.Instance.ClearCache();
                        LyricsCache.Instance.ClearCache();
                    }
                    else
                    {
                        PendingSyncQueue.Instance.FlushPending(Subsonic, ct);
                    }

                    bool forceFull = !NavidromeCatalog.Instance.HasData || serverChanged;
                    bool catalogChanged = false;
                    bool synced = forceFull
                        ? (catalogChanged = NavidromeCatalog.Instance.SyncFromServer(
                            Subsonic,
                            msg => Api.MB_SetBackgroundTaskMessage?.Invoke(msg),
                            null,
                            Settings.ArtworkSize,
                            ct,
                            startPrewarm: false))
                        : NavidromeCatalog.Instance.SmartSyncIfNeeded(
                            Subsonic,
                            Settings.ArtworkSize,
                            msg => Api.MB_SetBackgroundTaskMessage?.Invoke(msg),
                            out catalogChanged,
                            ct,
                            startPrewarm: !isInitialConfigure);

                    if (ct.IsCancellationRequested) return;

                    if (!forceFull && synced && !catalogChanged)
                    {
                        if (NavidromeCatalog.Instance.RefreshUserState(Subsonic, ct))
                            catalogChanged = true;
                    }

                    if (ct.IsCancellationRequested) return;

                    int newlyLinked = 0;
                    if (Settings.LinkLocalLibraryTracks && NavidromeCatalog.Instance.HasData)
                    {
                        var linkRes = LinkLocalLibraryInternal(allowEmbedPid: Settings.EmbedNavidromeIdInLocalTag, ct);
                        newlyLinked = linkRes.NewlyLinked;
                    }

                    if (ct.IsCancellationRequested) return;

                    bool shouldSyncState = (catalogChanged || isInitialConfigure || newlyLinked > 0) &&
                                           (Settings.SyncServerStarsToLibrary || Settings.SyncPlayCountsToLibrary);
                    if (shouldSyncState)
                        SyncStateToMusicBeeLibrary(pushLocalRatingsToServer: isInitialConfigure);

                    if (isInitialConfigure)
                        Refresh();

                    if (synced && (catalogChanged || isInitialConfigure))
                        ForceCacheAndLinkAllArtwork(false);
                    else
                        Api.MB_RefreshPanels?.Invoke();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested)
                        Api.MB_SetBackgroundTaskMessage?.Invoke($"Navidrome startup sync error: {FriendlyErrors.FormatException(ex)}");
                }
            }, ct);
        }
    }
}
