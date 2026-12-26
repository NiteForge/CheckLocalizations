using CheckLocalizations.Models;
using CommonPluginsShared;
using CommonPluginsShared.Collections;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace CheckLocalizations.Services
{
    /// <summary>
    /// Plugin database for per-game localization data (Steam / PCGamingWiki / manual).
    /// </summary>
    public class LocalizationsDatabase : PluginDatabaseObject<CheckLocalizationsSettings, GameLocalizations, Models.Localization>
    {
        private readonly object _localizationsApiLock = new object();
        private LocalizationsApi _localizationsApi;

        /// <summary>
        /// Initializes a new instance of the <see cref="LocalizationsDatabase"/> class.
        /// </summary>
        /// <param name="pluginSettings">Plugin settings model.</param>
        /// <param name="pluginUserDataPath">Playnite user data path for this plugin.</param>
        public LocalizationsDatabase(CheckLocalizationsSettings pluginSettings, string pluginUserDataPath) : base(pluginSettings, "CheckLocalizations", pluginUserDataPath)
        {
            TagBefore = "[CL]";
        }

        /// <inheritdoc/>
        public override GameLocalizations Get(Guid id, bool onlyCache = false, bool force = false)
        {
            GameLocalizations gameLocalizations = GetOnlyCache(id);

            if ((gameLocalizations == null && !onlyCache) || force)
            {
                gameLocalizations = GetWeb(id);
                AddOrUpdate(gameLocalizations);
            }
            else if (gameLocalizations != null && !onlyCache && gameLocalizations.Items.Count(x => x.IsManual) != 0 && gameLocalizations.Items.Count(x => !x.IsManual) == 0)
            {
                if (!gameLocalizations.HasChecked)
                {
                    GameLocalizations dataWeb = GetWeb(id);

                    gameLocalizations.Items = gameLocalizations.Items.Concat(dataWeb.Items).ToList();
                    gameLocalizations.HasChecked = true;

                    Update(gameLocalizations);
                }
            }
            else if (gameLocalizations == null)
            {
                // onlyCache miss: return an in-memory default (IsSaved=false) without persisting.
                // Reached only when onlyCache is true (otherwise the GetWeb branch runs first).
                Game game = API.Instance.Database.Games.Get(id);
                if (game != null)
                {
                    gameLocalizations = GetDefault(game);
                }
            }

            return gameLocalizations;
        }

        /// <inheritdoc/>
        public override void Add(GameLocalizations itemToAdd)
        {
            itemToAdd?.SortItemsByDisplayName();
            base.Add(itemToAdd);
        }

        /// <inheritdoc/>
        public override void Update(GameLocalizations itemToUpdate)
        {
            itemToUpdate?.SortItemsByDisplayName();
            base.Update(itemToUpdate);
        }

        /// <inheritdoc/>
        public override GameLocalizations GetWeb(Guid id)
        {
            return GetOrCreateLocalizationsApi().GetLocalizations(id);
        }

        private LocalizationsApi GetOrCreateLocalizationsApi()
        {
            if (_localizationsApi != null)
            {
                return _localizationsApi;
            }

            lock (_localizationsApiLock)
            {
                if (_localizationsApi == null)
                {
                    _localizationsApi = new LocalizationsApi();
                }

                return _localizationsApi;
            }
        }

        /// <summary>
        /// High-speed parallel refresh: prefetches all Steam games in 50-item IStoreBrowseService batches
        /// (~5 seconds for 3,000 games) and processes remaining non-Steam lookups with bounded concurrency.
        /// </summary>
        public override void Refresh(IEnumerable<Guid> ids, string message)
        {
            List<Guid> idList = FilterLibraryGameIds(ids).ToList();
            if (idList.Count == 0)
            {
                return;
            }

            string title = string.IsNullOrWhiteSpace(message)
                ? $"{PluginName} - {ResourceProvider.GetString("LOCCommonProcessing")}"
                : $"{PluginName} - {message}";

            var progressOptions = new GlobalProgressOptions(title, true)
            {
                IsIndeterminate = false
            };

            API.Instance.Dialogs.ActivateGlobalProgress(args =>
            {
                args.ProgressMaxValue = idList.Count;
                args.CurrentProgressValue = 0;

                try
                {
                    List<Game> gamesToProcess = idList
                        .Select(id => API.Instance.Database.Games.Get(id))
                        .Where(g => g != null)
                        .ToList();

                    // Phase 1: Ultra-fast 50-item Steam batch prefetch with live progress bar
                    args.Text = $"{title}\n\nSteam Batch Prefetch ({gamesToProcess.Count} games)...";
                    Clients.SteamLocalizations.PrefetchSteamBatch(gamesToProcess, args.CancelToken, (doneBatches, totalBatches) =>
                    {
                        args.ProgressMaxValue = totalBatches;
                        args.CurrentProgressValue = doneBatches;
                        args.Text = $"{title}\n\nSteam Batch {doneBatches}/{totalBatches}...";
                    });

                    // Phase 2: Bounded parallel processing (6 workers) with safe database batching
                    args.ProgressMaxValue = gamesToProcess.Count;
                    args.CurrentProgressValue = 0;
                    int completed = 0;
                    var parallelOpts = new System.Threading.Tasks.ParallelOptions
                    {
                        MaxDegreeOfParallelism = 6,
                        CancellationToken = args.CancelToken
                    };

                    using (API.Instance.Database.BufferedUpdate())
                    {
                        System.Threading.Tasks.Parallel.ForEach(gamesToProcess, parallelOpts, game =>
                        {
                            if (args.CancelToken.IsCancellationRequested)
                            {
                                return;
                            }

                            try
                            {
                                RefreshNoLoader(game.Id, args.CancelToken);
                            }
                            catch (OperationCanceledException)
                            {
                                // Expected on cancel
                            }
                            catch (Exception ex)
                            {
                                Common.LogError(ex, false, $"Refresh error for {game.Name}", true, PluginName);
                            }
                            finally
                            {
                                int done = Interlocked.Increment(ref completed);
                                args.CurrentProgressValue = done;
                                args.Text = $"{title}\n\n{done}/{gamesToProcess.Count}\n{game.Name}";
                            }
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    Logger.Info("[LocalizationsDatabase] Refresh cancelled by user.");
                }
                finally
                {
                    Clients.SteamLocalizations.ClearBatchCache();
                }
            }, progressOptions);
        }

        /// <inheritdoc/>
        public override void RefreshNoLoader(Guid id, CancellationToken cancellationToken = default)
        {
            Game game = API.Instance.Database.Games.Get(id);
            Logger.Info($"RefreshNoLoader({game?.Name} - {game?.Id})");

            GameLocalizations loadedItem = Get(id, true);
            if (!PluginSettings.UpdateWhenHasManual && (loadedItem?.HasManual() ?? false))
            {
                return;
            }

            GameLocalizations webItem = GetWeb(id);

            if (webItem != null && loadedItem != null)
            {
                // Add manual items
                foreach (Models.Localization item in loadedItem.Items.Where(x => x.IsManual))
                {
                    webItem.Items.Add(item);
                    if (!PluginSettings.AddedSimilarWhenManual)
                    {
                        int idx = webItem.Items.FindIndex(x => x.Language == item.Language);
                        if (idx > -1)
                        {
                            webItem.Items.RemoveAt(idx);
                        }
                    }
                }

                if (!ReferenceEquals(loadedItem, webItem))
                {
                    Update(webItem);
                }
            }

            ActionAfterRefresh(webItem);
        }

        /// <summary>
        /// Removes plugin data for a game while keeping manual languages when present.
        /// </summary>
        /// <param name="id">Game identifier.</param>
        /// <returns><c>true</c> when processing completed.</returns>
        public bool RemoveWithManual(Guid id)
        {
            return RemoveWithManual(new List<Guid> { id });
        }

        /// <summary>
        /// Removes plugin data for games while keeping manual languages when present.
        /// </summary>
        /// <param name="ids">Game identifiers.</param>
        /// <returns><c>true</c> when processing completed.</returns>
        public bool RemoveWithManual(List<Guid> ids)
        {
            foreach (Guid id in ids)
            {
                try
                {
                    GameLocalizations gameLocalizations = GetOnlyCache(id);

                    if (gameLocalizations == null || !gameLocalizations.HasData)
                    {
                        continue;
                    }

                    if (gameLocalizations.Items == null)
                    {
                        gameLocalizations.Items = new List<Models.Localization>();
                    }

                    if (gameLocalizations.Items.Where(x => x.IsManual).Count() == 0)
                    {
                        _ = Remove(id);
                    }
                    else
                    {
                        List<Models.Localization> ItemsManual = gameLocalizations.Items.Where(x => x.IsManual).ToList();
                        gameLocalizations.Items = null;
                        gameLocalizations.Items = ItemsManual;
                        gameLocalizations.HasChecked = false;

                        Common.LogDebug($"[LocalizationsDatabase] RemoveWithManual keepManual id={id} manualCount={ItemsManual.Count}");

                        Update(gameLocalizations);
                    }
                }
                catch (Exception ex)
                {
                    Common.LogError(ex, false, true, PluginName);
                }
            }

            return true;
        }

        #region Tag

        /// <inheritdoc/>
        protected override bool AppendPluginTag(Game game)
        {
            GameLocalizations item = Get(game, true);
            if (item == null)
            {
                return false;
            }

            if (item.HasData)
            {
                try
                {
                    bool modified = false;

                    if (PluginSettings.EnableTagSingle)
                    {
                        foreach (GameLanguage gameLanguage in PluginSettings.GameLanguages
                            .Where(x => x.IsTag && item.Items.Any(y => x.Name.Equals(y.Language, StringComparison.OrdinalIgnoreCase))))
                        {
                            Guid? tagId = FindGoodPluginTags(gameLanguage.DisplayName);
                            if (tagId != null && (game.TagIds == null || !game.TagIds.Contains(tagId.Value)))
                            {
                                AppendTagId(game, tagId.Value);
                                modified = true;
                            }
                        }
                    }

                    if (PluginSettings.EnableTagAudio)
                    {
                        foreach (GameLanguage gameLanguage in PluginSettings.GameLanguages
                            .Where(x => x.IsTag && item.Items.Any(y => x.Name.Equals(y.Language, StringComparison.OrdinalIgnoreCase) && y.IsOkAudio)))
                        {
                            Guid? tagId = FindGoodPluginTags("🔈" + gameLanguage.DisplayName);
                            if (tagId != null && (game.TagIds == null || !game.TagIds.Contains(tagId.Value)))
                            {
                                AppendTagId(game, tagId.Value);
                                modified = true;
                            }
                        }
                    }

                    return modified;
                }
                catch (Exception ex)
                {
                    Common.LogError(ex, false, $"Tag insert error with {game.Name}", true, PluginName, string.Format(ResourceProvider.GetString("LOCCommonNotificationTagError"), game.Name));
                    return false;
                }
            }

            if (TagMissing)
            {
                Guid? noDataTagId = AddNoDataTag();
                if (noDataTagId != null)
                {
                    AppendTagId(game, noDataTagId.Value);
                    return true;
                }
            }

            return false;
        }

        #endregion

        /// <inheritdoc/>
        public override void SetThemesResources(Game game)
        {
            GameLocalizations gameLocalizations = Get(game, true);

            if (gameLocalizations == null)
            {
                PluginSettings.HasData = false;
                PluginSettings.HasNativeSupport = false;
                PluginSettings.ListNativeSupport = new List<Models.Localization>();
            }
            else
            {
                PluginSettings.HasData = gameLocalizations.HasData;
                PluginSettings.HasNativeSupport = gameLocalizations.HasNativeSupport();
                PluginSettings.ListNativeSupport = gameLocalizations.Items;
            }
        }
    }
}
