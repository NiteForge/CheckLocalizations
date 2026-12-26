using CheckLocalizations.Models;
using CheckLocalizations.Services;
using CommonPluginsShared;
using CommonPluginsStores.Models;
using CommonPluginsStores.Steam;
using Newtonsoft.Json.Linq;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using static CommonPluginsShared.PlayniteTools;

namespace CheckLocalizations.Clients
{
    /// <summary>
    /// Fetches localization support data from Steam using Valve's high-speed 50-item batch
    /// IStoreBrowseService/GetItems/v1 API (with full UI, Audio, and Subtitles flags).
    /// </summary>
    public class SteamLocalizations
    {
        private static ILogger Logger => LogManager.GetLogger();

        private static LocalizationsDatabase PluginDatabase => CheckLocalizations.PluginDatabase;

        private static readonly HttpClient BrowseHttp = CreateHttpClient();
        private static readonly Regex SteamUrlRegex = new Regex(@"store\.steampowered\.com/app/(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly ConcurrentDictionary<uint, ClientLocalizationsResult> BatchCache = new ConcurrentDictionary<uint, ClientLocalizationsResult>();

        private static readonly Dictionary<int, string> SteamELanguageMap = new Dictionary<int, string>
        {
            { 0,  "English" },
            { 1,  "German" },
            { 2,  "French" },
            { 3,  "Italian" },
            { 4,  "Korean" },
            { 5,  "Spanish" },
            { 6,  "Simplified Chinese" },
            { 7,  "Traditional Chinese" },
            { 8,  "Russian" },
            { 9,  "Thai" },
            { 10, "Japanese" },
            { 11, "Portuguese" },
            { 12, "Polish" },
            { 13, "Danish" },
            { 14, "Dutch" },
            { 15, "Finnish" },
            { 16, "Norwegian" },
            { 17, "Swedish" },
            { 18, "Hungarian" },
            { 19, "Czech" },
            { 20, "Romanian" },
            { 21, "Turkish" },
            { 22, "Brazilian Portuguese" },
            { 23, "Bulgarian" },
            { 24, "Greek" },
            { 25, "Arabic" },
            { 26, "Ukrainian" },
            { 27, "Spanish - Latin America" },
            { 28, "Vietnamese" },
            { 29, "Indonesian" }
        };

        private SteamApi SteamApi { get; set; }

        private static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CheckLocalizationsReforged/4.0 (Playnite)");
            return client;
        }

        public SteamLocalizations()
        {
            SteamApi = new SteamApi(PluginDatabase.PluginName, ExternalPlugin.CheckLocalizations);
        }

        /// <summary>
        /// Fast, zero-network Steam AppID extraction from Steam library GameId or game Links.
        /// </summary>
        public static bool TryGetFastSteamAppId(Game game, out uint appId)
        {
            appId = 0;
            if (game == null) return false;

            if (BuiltinExtensions.GetExtensionFromId(game.PluginId) == BuiltinExtension.SteamLibrary &&
                uint.TryParse(game.GameId, out uint parsed) && parsed > 0)
            {
                appId = parsed;
                return true;
            }

            if (game.Links != null)
            {
                foreach (Link link in game.Links)
                {
                    if (string.IsNullOrWhiteSpace(link?.Url)) continue;
                    Match m = SteamUrlRegex.Match(link.Url);
                    if (m.Success && uint.TryParse(m.Groups[1].Value, out uint linked) && linked > 0)
                    {
                        appId = linked;
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Clears the in-memory batch cache after a bulk refresh completes.
        /// </summary>
        public static void ClearBatchCache()
        {
            BatchCache.Clear();
        }

        /// <summary>
        /// Prefetches Steam supported languages for up to thousands of games in 50-item HTTP batches
        /// with bounded concurrency and live progress reporting.
        /// </summary>
        public static void PrefetchSteamBatch(IEnumerable<Game> games, CancellationToken ct = default, Action<int, int> onProgress = null)
        {
            if (games == null) return;

            List<uint> appIds = new List<uint>();
            foreach (Game g in games)
            {
                if (TryGetFastSteamAppId(g, out uint id) && !BatchCache.ContainsKey(id))
                {
                    appIds.Add(id);
                }
            }

            List<uint> distinctIds = appIds.Distinct().ToList();
            if (distinctIds.Count == 0) return;

            Logger.Info($"[SteamBatch] Prefetching supported languages for {distinctIds.Count} Steam games in 50-item batches...");
            FetchBrowseBatchSync(distinctIds, ct, onProgress);
        }

        private static void FetchBrowseBatchSync(List<uint> appIds, CancellationToken ct, Action<int, int> onProgress = null)
        {
            const int batchSize = 50;
            var chunks = new List<List<uint>>();
            for (int offset = 0; offset < appIds.Count; offset += batchSize)
            {
                chunks.Add(appIds.Skip(offset).Take(batchSize).ToList());
            }

            int completedBatches = 0;
            int totalBatches = chunks.Count;
            var opts = new ParallelOptions
            {
                MaxDegreeOfParallelism = 3,
                CancellationToken = ct
            };

            try
            {
                Parallel.ForEach(chunks, opts, chunk =>
                {
                    if (ct.IsCancellationRequested) return;
                    try
                    {
                        string idsJson = string.Join(",", chunk.Select(id => $"{{\"appid\":{id}}}"));
                        string inputJson = $"{{\"ids\":[{idsJson}],\"context\":{{\"language\":\"english\",\"country_code\":\"US\"}},\"data_request\":{{\"include_basic_info\":true,\"include_supported_languages\":true}}}}";
                        string url = "https://api.steampowered.com/IStoreBrowseService/GetItems/v1/?input_json=" + Uri.EscapeDataString(inputJson);

                        using (HttpResponseMessage resp = BrowseHttp.GetAsync(url, ct).GetAwaiter().GetResult())
                        {
                            if (resp.IsSuccessStatusCode)
                            {
                                string body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                                JObject root = JObject.Parse(body);
                                JArray items = root["response"]?["store_items"] as JArray;
                                if (items != null)
                                {
                                    foreach (JToken token in items)
                                    {
                                        uint id = token["appid"]?.Value<uint>() ?? 0;
                                        if (id == 0) continue;
                                        BatchCache[id] = ParseBrowseLanguages(id, token);
                                    }
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn(ex, $"[SteamBatch] IStoreBrowseService batch failed for {chunk.Count} games.");
                    }
                    finally
                    {
                        int done = Interlocked.Increment(ref completedBatches);
                        onProgress?.Invoke(done, totalBatches);
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Expected on cancel
            }
        }

        private static ClientLocalizationsResult ParseBrowseLanguages(uint appId, JToken token)
        {
            var result = new ClientLocalizationsResult
            {
                Url = $"https://store.steampowered.com/app/{appId}/",
                GameName = token["name"]?.Value<string>() ?? string.Empty
            };

            JArray langs = token["supported_languages"] as JArray;
            if (langs == null) return result;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JToken entry in langs)
            {
                int eLang = entry["elanguage"]?.Value<int>() ?? -1;
                if (!SteamELanguageMap.TryGetValue(eLang, out string langName)) continue;
                if (!seen.Add(langName)) continue;

                bool ui = entry["supported"]?.Value<bool>() ?? false;
                bool audio = entry["full_audio"]?.Value<bool>() ?? false;
                bool sub = entry["subtitles"]?.Value<bool>() ?? false;

                if (!ui && !audio && !sub) continue;

                result.Items.Add(new Localization
                {
                    Language = langName,
                    Ui = ui ? SupportStatus.Native : SupportStatus.NoNative,
                    Audio = audio ? SupportStatus.Native : SupportStatus.NoNative,
                    Sub = sub ? SupportStatus.Native : SupportStatus.NoNative,
                    Notes = string.Empty,
                    IsManual = false
                });
            }

            return result;
        }

        /// <summary>
        /// Downloads localization rows for <paramref name="game"/> from Steam.
        /// Uses the 50-item batch cache or a single fast IStoreBrowseService call first.
        /// </summary>
        public ClientLocalizationsResult GetLocalizations(Game game)
        {
            ClientLocalizationsResult result = new ClientLocalizationsResult();
            uint appId = 0;

            try
            {
                if (!TryGetFastSteamAppId(game, out appId))
                {
                    appId = SteamApi.GetAppId(game);
                }

                if (appId == 0)
                {
                    return result;
                }

                // 1. Fast path: Batch cache hit (0 ms)
                if (BatchCache.TryGetValue(appId, out ClientLocalizationsResult cached) && cached != null)
                {
                    return CloneResult(cached);
                }

                // 2. Fast single-item IStoreBrowseService call (full UI + Audio + Subtitles in 1 JSON call)
                FetchBrowseBatchSync(new List<uint> { appId }, CancellationToken.None);
                if (BatchCache.TryGetValue(appId, out ClientLocalizationsResult fetched) && fetched != null && fetched.Items.Count > 0)
                {
                    return CloneResult(fetched);
                }

                // 3. Fallback to legacy SteamApi store scraper
                result.Url = $"https://store.steampowered.com/app/{appId}/";
                result.GameName = game?.Name ?? string.Empty;

                GameInfos gameInfos = SteamApi.GetGameInfos(appId.ToString(), null);
                if (gameInfos == null || gameInfos.Languages.IsNullOrEmpty())
                {
                    return result;
                }

                string[] dataSplited = gameInfos.Languages.Split(new string[] { "<br>" }, StringSplitOptions.None);
                string[] listLocalizations = dataSplited[0].Split(',');

                foreach (string localization in listLocalizations)
                {
                    SupportStatus ui = SupportStatus.Native;
                    SupportStatus audio = SupportStatus.Unknown;
                    SupportStatus sub = SupportStatus.Unknown;

                    if (localization.Contains("<strong>*</strong>"))
                    {
                        audio = SupportStatus.Native;
                        sub = SupportStatus.Native;
                    }

                    string language = localization.Replace("<strong>*</strong>", string.Empty).Trim();
                    switch (language)
                    {
                        case "Portuguese - Brazil": language = "Brazilian Portuguese"; break;
                        case "Spanish - Spain": language = "Spanish"; break;
                        case "Spanish - Latam":
                        case "Latin American Spanish": language = "Spanish - Latin America"; break;
                        case "Chinese Simplified": language = "Simplified Chinese"; break;
                        case "Chinese Traditional": language = "Traditional Chinese"; break;
                        case "French - Canada":
                        case "French (Canada)": language = "Canadian French"; break;
                    }

                    if (!string.IsNullOrWhiteSpace(language))
                    {
                        result.Items.Add(new Localization
                        {
                            Language = language,
                            Ui = ui,
                            Audio = audio,
                            Sub = sub,
                            Notes = string.Empty,
                            IsManual = false
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Common.LogError(ex, false, $"[Steam] get localizations failed game=\"{game?.Name}\" appId={appId}", true, PluginDatabase.PluginName);
            }

            return result;
        }

        private static ClientLocalizationsResult CloneResult(ClientLocalizationsResult src)
        {
            var copy = new ClientLocalizationsResult
            {
                Url = src.Url,
                GameName = src.GameName
            };
            foreach (Localization item in src.Items)
            {
                copy.Items.Add(new Localization
                {
                    Language = item.Language,
                    Ui = item.Ui,
                    Audio = item.Audio,
                    Sub = item.Sub,
                    Notes = item.Notes,
                    IsManual = item.IsManual
                });
            }
            return copy;
        }
    }
}
