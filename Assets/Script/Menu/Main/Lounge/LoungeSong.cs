using System;
using System.Collections.Generic;
using System.Linq;
using Cysharp.Threading.Tasks;
using YARG.Core;
using YARG.Core.Chart;
using YARG.Core.Extensions;
using YARG.Core.Logging;
using YARG.Core.Song;
using YARG.Menu.Persistent;
using YARG.Settings;
using YARG.Venue.Characters;
using AnimationType = YARG.Core.Chart.AnimationEvent.AnimationType;

namespace YARG.Menu.Main
{
    /// <summary>
    /// Follows the chart of the song the menu's music player is playing.
    /// </summary>
    public class LoungeSong
    {
        private class LoadedParts
        {
            public SyncTrack                    SyncTrack;
            public List<LipsyncEvent>           LeadLipsync;
            public (double Start, double End)[] LeadLines;
            public double[]                     LeftDrumHits;
            public double[]                     RightDrumHits;
        }

        private const double DEFAULT_TEMPO = 120;

        private static readonly HashSet<AnimationType> LeftHandHits = new()
        {
            AnimationType.SnareLhHard, AnimationType.SnareLhSoft, AnimationType.HihatLeftHand, AnimationType.RideLh,
            AnimationType.Crash1LhHard, AnimationType.Crash1LhSoft, AnimationType.Crash2LhHard,
            AnimationType.Crash2LhSoft, AnimationType.Tom1LeftHand, AnimationType.Tom2LeftHand,
            AnimationType.FloorTomLeftHand,
        };

        private static readonly HashSet<AnimationType> RightHandHits = new()
        {
            AnimationType.SnareRhHard, AnimationType.SnareRhSoft, AnimationType.HihatRightHand, AnimationType.RideRh,
            AnimationType.Crash1RhHard, AnimationType.Crash1RhSoft, AnimationType.Crash2RhHard,
            AnimationType.Crash2RhSoft, AnimationType.Tom1RightHand, AnimationType.Tom2RightHand,
            AnimationType.FloorTomRightHand, AnimationType.PercussionRightHand,
        };

        private SongEntry _song;
        private SyncTrack _syncTrack;

        /// <summary>
        /// Seconds into the chart, or null while there is nothing to move along to.
        /// </summary>
        public double? Time { get; private set; }

        /// <summary>
        /// Quarter notes since the start of the song, or null while there is nothing to move along to.
        /// </summary>
        public double? QuarterNotes { get; private set; }

        /// <summary>
        /// The song's current tempo in beats per minute. Only meaningful while <see cref="QuarterNotes"/> has a value.
        /// </summary>
        public float Tempo { get; private set; }

        /// <summary>
        /// The lead singer's mouth shapes, or null if the song has no vocals or is still loading.
        /// </summary>
        public List<LipsyncEvent> LeadLipsync { get; private set; }

        /// <summary>
        /// When the lead singer starts and finishes each line, in order.
        /// </summary>
        public (double Start, double End)[] LeadLines { get; private set; } = Array.Empty<(double, double)>();

        /// <summary>
        /// When the drummer's left hand hits something, in order. Both hands are empty for a song without drums.
        /// </summary>
        public double[] LeftDrumHits { get; private set; } = Array.Empty<double>();
        public double[] RightDrumHits { get; private set; } = Array.Empty<double>();

        public void Update()
        {
            if (MusicPlayer.NowPlaying != _song)
            {
                _song = MusicPlayer.NowPlaying;
                _syncTrack = null;
                LeadLipsync = null;
                LeadLines = Array.Empty<(double, double)>();
                LeftDrumHits = Array.Empty<double>();
                RightDrumHits = Array.Empty<double>();
                LoadChart(_song).Forget();
            }

            Time = GetChartTime();
            QuarterNotes = null;

            if (Time is { } time)
            {
                QuarterNotes = _syncTrack.GetQuarterNotePosition(time);
                Tempo = (float) (_syncTrack.Tempos.LowerBoundElement(time)?.BeatsPerMinute ?? DEFAULT_TEMPO);
            }
        }

        private double? GetChartTime()
        {
            var musicPlayer = HelpBar.Instance != null ? HelpBar.Instance.MusicPlayer : null;
            if (_syncTrack == null || musicPlayer == null || musicPlayer.PlaybackTime is not { } playbackTime)
            {
                return null;
            }

            double audioCalibration = SettingsManager.Settings.AudioCalibration.Value / 1000.0;
            double chartTime = playbackTime - audioCalibration - _song.SongOffsetSeconds;
            return chartTime >= 0 ? chartTime : null;
        }

        private async UniTaskVoid LoadChart(SongEntry song)
        {
            if (song == null)
            {
                return;
            }

            try
            {
                var parts = await UniTask.RunOnThreadPool(() => LoadParts(song));
                if (parts != null && song == _song)
                {
                    _syncTrack = parts.SyncTrack;
                    LeadLipsync = parts.LeadLipsync;
                    LeadLines = parts.LeadLines;
                    LeftDrumHits = parts.LeftDrumHits;
                    RightDrumHits = parts.RightDrumHits;
                }
            }
            catch (Exception ex)
            {
                YargLogger.LogException(ex, "Failed to load the chart of the menu's song");
            }
        }

        private static LoadedParts LoadParts(SongEntry song)
        {
            var chart = song.LoadChart();
            if (chart == null)
            {
                return null;
            }

            SongChart.LoadLipsync(chart, song);
            var lipsync = GetMouthShapes(chart.LipsyncEventsByPart[0]);
            var drumming = GetDrumming(chart);
            return new LoadedParts
            {
                SyncTrack = chart.SyncTrack,
                LeadLipsync = lipsync,
                LeadLines = lipsync != null
                    ? LoungeLyricLines.Find(chart, lipsync)
                    : Array.Empty<(double, double)>(),
                LeftDrumHits = GetHitTimes(drumming, LeftHandHits),
                RightDrumHits = GetHitTimes(drumming, RightHandHits),
            };
        }

        private static List<AnimationEvent> GetDrumming(SongChart chart)
        {
            if (!chart.ProDrums.TryGetDifficulty(Difficulty.Expert, out var drums))
            {
                return new List<AnimationEvent>();
            }

            var authored = chart.ProDrums.Animations.AnimationEvents;
            return authored.Count > 0 ? authored : new DrumCharacterHelper().GetDrumAnimations(drums.Notes);
        }

        private static double[] GetHitTimes(List<AnimationEvent> drumming, HashSet<AnimationType> hits)
        {
            return drumming
                .Where(drumEvent => hits.Contains(drumEvent.Type))
                .Select(drumEvent => drumEvent.Time)
                .Distinct()
                .OrderBy(time => time)
                .ToArray();
        }

        // The charts' frowns and squints are meant for the stage; in the lounge everyone's face stays relaxed
        private static List<LipsyncEvent> GetMouthShapes(List<LipsyncEvent> lipsync)
        {
            return lipsync?.Where(lipsyncEvent => VRMCharacter.IsMouthShape(lipsyncEvent.Type)).ToList();
        }
    }
}
