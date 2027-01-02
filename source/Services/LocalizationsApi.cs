using CheckLocalizations.Clients;
using CheckLocalizations.Clients.RetroAchievements;
using CheckLocalizations.Models;
using CommonPluginsShared;
using CommonPluginsShared.Extensions;
using CommonPluginsShared.Models;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static CommonPluginsShared.PlayniteTools;

namespace CheckLocalizations.Services
{
    /// <summary>
    /// Orchestrates localization download from PCGamingWiki, Steam, and optionally RetroAchievements.
    /// </summary>
    public class LocalizationsApi : IDisposable
    {
        private PCGamingWikiLocalizations PCGamingWikiLocalizations { get; set; }
        private SteamLocalizations SteamLocalizations { get; set; }
        private RetroAchievementsLocalizations RetroAchievementsLocalizations { get; set; }

        /// <summary>
        /// Initializes a new instance of the <see cref="LocalizationsApi"/> class.
        /// </summary>
        public LocalizationsApi()
        {
            PCGamingWikiLocalizations = new PCGamingWikiLocalizations();
            SteamLocalizations = new SteamLocalizations();
            RetroAchievementsLocalizations = new RetroAchievementsLocalizations();
        }

        /// <summary>
        /// Gets localizations for a game by identifier.
        /// </summary>
        /// <param name="Id">Playnite game id.</param>
        /// <returns>Merged localization entry.</returns>
        public GameLocalizations GetLocalizations(Guid Id)
        {
            return GetLocalizations(API.Instance.Database.Games.Get(Id));
        }

        /// <summary>
        /// Gets localizations by union of PCGamingWiki, Steam, and RetroAchievements rows (PCGamingWiki wins on overlap; then Steam; then RA).
        /// </summary>
        /// <param name="game">Playnite game.</param>
        /// <returns>Merged localization entry.</returns>
        public GameLocalizations GetLocalizations(Game game)
        {
            GameLocalizations gameLocalizations = CheckLocalizations.PluginDatabase.GetDefault(game);

            ClientLocalizationsResult wikiResult = null;
            ClientLocalizationsResult steamResult = null;
            ClientLocalizationsResult raResult = null;

            bool runRetroAchievements = ShouldRunRetroAchievements(game);

            // Fast path: check Steam first (0 ms when prefetched via 50-item IStoreBrowseService batch,
            // with full UI + Audio + Subtitles flags). Only query PCGamingWiki when Steam has no data.
            steamResult = SteamLocalizations.GetLocalizations(game);
            List<Localization> localizationsSteam = steamResult?.Items ?? new List<Localization>();

            if (localizationsSteam.Count == 0)
            {
                try
                {
                    wikiResult = PCGamingWikiLocalizations.GetLocalizations(game);
                }
                catch (Exception ex)
                {
                    Common.LogError(ex, false, $"[LocalizationsApi] PCGamingWiki lookup failed for {game?.Name}", true, CheckLocalizations.PluginDatabase.PluginName);
                }
            }

            if (runRetroAchievements)
            {
                try
                {
                    raResult = RetroAchievementsLocalizations.GetLocalizations(game);
                }
                catch (Exception ex)
                {
                    Common.LogError(ex, false, $"[LocalizationsApi] RetroAchievements lookup failed for {game?.Name}", true, CheckLocalizations.PluginDatabase.PluginName);
                }
            }

            List<Localization> localizationsGamingWiki = wikiResult?.Items ?? new List<Localization>();
            List<Localization> localizationsRa = raResult?.Items ?? new List<Localization>();

            // Union by language: PCGW first (if fetched), then Steam, then RA.
            List<Localization> localizations = new List<Localization>(localizationsGamingWiki);
            int addedFromSteam = AddMissingLanguages(localizations, localizationsSteam);
            int addedFromRa = AddMissingLanguages(localizations, localizationsRa);

            gameLocalizations.SourcesLink = ResolveSourcesLink(wikiResult, steamResult, raResult, localizationsGamingWiki.Count, localizationsSteam.Count, localizationsRa.Count);

            Common.LogDebug($"[LocalizationsApi] merge game=\"{game.Name}\" wiki={localizationsGamingWiki.Count} steam={localizationsSteam.Count} addedFromSteam={addedFromSteam} ra={localizationsRa.Count} addedFromRa={addedFromRa} runRa={runRetroAchievements} total={localizations.Count} sourceLink={gameLocalizations.SourcesLink?.Name}");

            gameLocalizations.Items = localizations;

            return gameLocalizations;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            PCGamingWikiLocalizations = null;
            SteamLocalizations = null;
            RetroAchievementsLocalizations = null;
        }

        /// <summary>
        /// RetroAchievements runs only for emulated games when the provider is enabled.
        /// Credentials are validated inside the client (Warn / notification when missing).
        /// </summary>
        private static bool ShouldRunRetroAchievements(Game game)
        {
            CheckLocalizationsSettings settings = CheckLocalizations.PluginDatabase?.PluginSettings;
            if (settings == null || !settings.EnableRetroAchievements)
            {
                return false;
            }

            return IsGameEmulated(game);
        }

        private static int AddMissingLanguages(List<Localization> target, List<Localization> source)
        {
            int added = 0;
            foreach (Localization row in source)
            {
                if (row?.Language == null)
                {
                    continue;
                }

                if (target.Any(existing => existing.Language.IsEqual(row.Language)))
                {
                    continue;
                }

                target.Add(row);
                added++;
            }

            return added;
        }

        private static SourceLink ResolveSourcesLink(
            ClientLocalizationsResult wikiResult,
            ClientLocalizationsResult steamResult,
            ClientLocalizationsResult raResult,
            int wikiCount,
            int steamCount,
            int raCount)
        {
            if (wikiCount > 0)
            {
                return new SourceLink
                {
                    Name = "PCGamingWiki",
                    GameName = wikiResult?.GameName,
                    Url = wikiResult?.Url
                };
            }

            if (steamCount > 0)
            {
                return new SourceLink
                {
                    Name = "Steam",
                    GameName = steamResult?.GameName,
                    Url = steamResult?.Url
                };
            }

            if (raCount > 0)
            {
                return new SourceLink
                {
                    Name = "RetroAchievements",
                    GameName = raResult?.GameName,
                    Url = raResult?.Url
                };
            }

            return new SourceLink
            {
                Name = "Steam",
                GameName = steamResult?.GameName,
                Url = steamResult?.Url
            };
        }
    }
}
