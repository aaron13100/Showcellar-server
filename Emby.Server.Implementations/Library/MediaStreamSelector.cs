// SlopTank modification notice: added or changed by SlopTank on 2026-09-05, 2026-09-09, 2026-10-14, 2026-10-31, 2026-11-15, 2026-12-05, 2026-12-11, 2026-12-14, 2026-12-24, 2026-12-27.
#pragma warning disable CS1591

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Model.Entities;

namespace Emby.Server.Implementations.Library
{
    public static class MediaStreamSelector
    {
        public static int? GetDefaultAudioStreamIndex(IReadOnlyList<MediaStream> streams, IReadOnlyList<string> preferredLanguages, bool preferDefaultTrack)
        {
            var sortedStreams = GetSortedStreams(streams, MediaStreamType.Audio, preferredLanguages).ToList();

            if (preferDefaultTrack)
            {
                var defaultStream = sortedStreams.FirstOrDefault(i => i.IsDefault);

                if (defaultStream is not null)
                {
                    return defaultStream.Index;
                }
            }

            return sortedStreams.FirstOrDefault()?.Index;
        }

        public static int? GetDefaultSubtitleStreamIndex(
            IEnumerable<MediaStream> streams,
            IReadOnlyList<string> preferredLanguages,
            SubtitlePlaybackMode mode,
            IReadOnlyList<string> audioTrackLanguages)
        {
            if (mode == SubtitlePlaybackMode.None)
            {
                return null;
            }

            // Sort in the following order: Renderable > Enabled by the file > External > Default > Spoken > No tag > Forced.
            // A picture (bitmap) subtitle cannot be drawn by a client, so selecting one
            // silently commits the server to burning it into the video, and that means a
            // full re-encode has to run before the first frame can be delivered.
            // Renderability therefore outranks every other preference here. GetStreamScore
            // already ranks text tracks above picture ones; this brings the default-index
            // selection into line with it.
            // A sidecar file is no reason to leave the language the file itself enables, so
            // that language outranks "external". Within a language the order is unchanged.
            var subtitleStreams = streams.Where(i => i.Type == MediaStreamType.Subtitle).ToList();
            var enabledLanguage = subtitleStreams
                .Where(i => i.IsDefault && !i.IsForced && !IsLanguageUndefined(i.Language))
                .OrderByDescending(i => i.IsExternal)
                .Select(i => i.Language)
                .FirstOrDefault();

            // The viewer's languages are the user's own when one is on offer, else the one being spoken.
            var preferenceAvailable = subtitleStreams.Any(x => preferredLanguages.Contains(x.Language, StringComparison.OrdinalIgnoreCase));
            var viewerLanguages = preferenceAvailable
                ? preferredLanguages
                : audioTrackLanguages.Where(x => !IsLanguageUndefined(x)).ToList();

            // Full subtitles that exist only as pictures are no reason to switch on another
            // language's text in their place. Untagged text is not known to be another language,
            // and with no preference to go by, a full track the file enables is its own choice.
            var viewerFullTracks = subtitleStreams
                .Where(x => !x.IsForced && viewerLanguages.Contains(x.Language, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (viewerFullTracks.Count > 0 && !viewerFullTracks.Any(x => x.IsTextSubtitleStream))
            {
                subtitleStreams.RemoveAll(x => x.IsTextSubtitleStream
                    && !IsLanguageUndefined(x.Language)
                    && !viewerLanguages.Contains(x.Language, StringComparison.OrdinalIgnoreCase)
                    && (preferenceAvailable || x.IsForced || !x.IsDefault));
            }

            var sortedStreams = subtitleStreams
                .OrderByDescending(x => x.IsTextSubtitleStream)
                .ThenByDescending(x => (x.IsDefault && !x.IsForced)
                    || (enabledLanguage is not null && string.Equals(x.Language, enabledLanguage, StringComparison.OrdinalIgnoreCase)))
                .ThenByDescending(x => x.IsExternal)
                .ThenByDescending(x => x.IsDefault)
                // Nothing in the flags tells equally flagged tracks apart: take the spoken language, not the first filename.
                .ThenByDescending(x => !preferenceAvailable && viewerLanguages.Contains(x.Language, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(x => !x.IsForced && MatchesPreferredLanguage(x.Language, preferredLanguages))
                .ThenByDescending(x => x.IsForced && MatchesPreferredLanguage(x.Language, preferredLanguages))
                .ThenByDescending(x => x.IsForced && IsLanguageUndefined(x.Language))
                .ThenByDescending(x => x.IsForced)
                .ToList();

            MediaStream? stream = null;

            if (mode == SubtitlePlaybackMode.Default)
            {
                // Load subtitles according to external, default and forced flags. When
                // those flags land on a picture track, honour the intent (subtitles on)
                // but move to a renderable one, because burning a bitmap in costs the
                // whole video re-encoded before the first frame arrives. If nothing
                // renderable exists, leave subtitles off rather than pay that price in a
                // mode nobody explicitly asked for; the track stays listed and one click
                // away.
                var flaggedForDisplay = sortedStreams.Any(x => x.IsExternal || x.IsDefault || x.IsForced);
                stream = flaggedForDisplay ? sortedStreams.FirstOrDefault(x => x.IsTextSubtitleStream) : null;

                // The file's flags decide that subtitles are shown; the user's language decides which full track.
                if (stream is not null && !stream.IsForced)
                {
                    stream = FirstFullTextStreamByPreference(sortedStreams, preferredLanguages) ?? stream;
                }
            }
            else if (mode == SubtitlePlaybackMode.Smart)
            {
                // Only attempt to load subtitles if the audio language is not one of the user's preferred subtitle languages.
                // If no subtitles of preferred language available, use none.
                // If the audio language is one of the user's preferred subtitle languages behave like OnlyForced.
                if (!audioTrackLanguages.Any(x => preferredLanguages.Contains(x, StringComparison.OrdinalIgnoreCase)))
                {
                    stream = FirstFullTextStreamByPreference(sortedStreams, preferredLanguages)
                        ?? sortedStreams.FirstOrDefault(x => x.IsTextSubtitleStream && MatchesPreferredLanguage(x.Language, preferredLanguages));
                }
                else
                {
                    stream = BehaviorOnlyForced(sortedStreams, preferredLanguages).FirstOrDefault();
                }
            }
            else if (mode == SubtitlePlaybackMode.Always)
            {
                // Always load (full/non-forced) subtitles of the user's preferred subtitle language if possible, otherwise OnlyForced behaviour.
                stream = FirstFullTextStreamByPreference(sortedStreams, preferredLanguages) ??
                    sortedStreams.FirstOrDefault(x => !x.IsForced && MatchesPreferredLanguage(x.Language, preferredLanguages)) ??
                    BehaviorOnlyForced(sortedStreams, preferredLanguages).FirstOrDefault();
            }
            else if (mode == SubtitlePlaybackMode.OnlyForced)
            {
                // Load subtitles that are flagged forced of the user's preferred subtitle language or with an undefined language
                stream = BehaviorOnlyForced(sortedStreams, preferredLanguages).FirstOrDefault();
            }

            return stream?.Index;
        }

        private static IEnumerable<MediaStream> GetSortedStreams(IEnumerable<MediaStream> streams, MediaStreamType type, IReadOnlyList<string> languagePreferences)
        {
            // Give some preference to external text subs for better performance
            return streams
                .Where(i => i.Type == type)
                .OrderByDescending(i => GetStreamScore(i, languagePreferences));
        }

        public static void SetSubtitleStreamScores(
            IReadOnlyList<MediaStream> streams,
            IReadOnlyList<string> preferredLanguages,
            SubtitlePlaybackMode mode,
            string audioTrackLanguage)
        {
            if (mode == SubtitlePlaybackMode.None)
            {
                return;
            }

            var sortedStreams = GetSortedStreams(streams, MediaStreamType.Subtitle, preferredLanguages).ToList();

            List<MediaStream>? filteredStreams = null;

            if (mode == SubtitlePlaybackMode.Default)
            {
                // Prefer embedded metadata over smart logic
                // Load subtitles according to external, default, and forced flags.
                filteredStreams = sortedStreams.Where(s => s.IsExternal || s.IsDefault || s.IsForced)
                    .ToList();
            }
            else if (mode == SubtitlePlaybackMode.Smart)
            {
                // Prefer smart logic over embedded metadata
                // Only attempt to load subtitles if the audio language is not one of the user's preferred subtitle languages, otherwise OnlyForced behavior.
                if (!preferredLanguages.Contains(audioTrackLanguage, StringComparison.OrdinalIgnoreCase))
                {
                    filteredStreams = sortedStreams.Where(s => MatchesPreferredLanguage(s.Language, preferredLanguages))
                        .ToList();
                }
                else
                {
                    filteredStreams = BehaviorOnlyForced(sortedStreams, preferredLanguages);
                }
            }
            else if (mode == SubtitlePlaybackMode.Always)
            {
                // Always load (full/non-forced) subtitles of the user's preferred subtitle language if possible, otherwise OnlyForced behavior.
                filteredStreams = sortedStreams.Where(s => !s.IsForced && MatchesPreferredLanguage(s.Language, preferredLanguages))
                    .ToList() ?? BehaviorOnlyForced(sortedStreams, preferredLanguages);
            }
            else if (mode == SubtitlePlaybackMode.OnlyForced)
            {
                // Load subtitles that are flagged forced of the user's preferred subtitle language or with an undefined language
                filteredStreams = BehaviorOnlyForced(sortedStreams, preferredLanguages);
            }

            // If filteredStreams is null, initialize it as an empty list to avoid null reference errors
            filteredStreams ??= new List<MediaStream>();

            foreach (var stream in filteredStreams)
            {
                stream.Score = GetStreamScore(stream, preferredLanguages);
            }
        }

        // The first full text track in the most wanted language that has one.
        private static MediaStream? FirstFullTextStreamByPreference(IReadOnlyList<MediaStream> sortedStreams, IReadOnlyList<string> preferredLanguages)
        {
            foreach (var language in preferredLanguages)
            {
                var match = sortedStreams.FirstOrDefault(x => x.IsTextSubtitleStream
                    && !x.IsForced
                    && string.Equals(x.Language, language, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    return match;
                }
            }

            return null;
        }

        private static bool MatchesPreferredLanguage(string language, IReadOnlyList<string> preferredLanguages)
        {
            // If preferredLanguages is empty, treat it as "any language" (wildcard)
            return preferredLanguages.Count == 0 ||
                preferredLanguages.Contains(language, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsLanguageUndefined(string language)
        {
            // Check for null, empty, or known placeholders
            return string.IsNullOrEmpty(language) ||
                language.Equals("und", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("undetermined", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("mul", StringComparison.OrdinalIgnoreCase) ||
                language.Equals("zxx", StringComparison.OrdinalIgnoreCase);
        }

        private static List<MediaStream> BehaviorOnlyForced(IEnumerable<MediaStream> sortedStreams, IReadOnlyList<string> preferredLanguages)
        {
            return sortedStreams
                .Where(s => s.IsForced && (MatchesPreferredLanguage(s.Language, preferredLanguages) || IsLanguageUndefined(s.Language)))
                .OrderByDescending(s => MatchesPreferredLanguage(s.Language, preferredLanguages))
                .ThenByDescending(s => IsLanguageUndefined(s.Language))
                .ToList();
        }

        internal static int GetStreamScore(MediaStream stream, IReadOnlyList<string> languagePreferences)
        {
            var index = languagePreferences.FindIndex(x => string.Equals(x, stream.Language, StringComparison.OrdinalIgnoreCase));
            var score = index == -1 ? 1 : 101 - index;
            score = (score * 10) + (stream.IsForced ? 2 : 1);
            score = (score * 10) + (stream.IsDefault ? 2 : 1);
            score = (score * 10) + (stream.SupportsExternalStream ? 2 : 1);
            score = (score * 10) + (stream.IsTextSubtitleStream ? 2 : 1);
            score = (score * 10) + (stream.IsExternal ? 2 : 1);
            return score;
        }
    }
}
