using System;
using System.Collections.Generic;
using System.Linq;
using YARG.Core.Chart;

namespace YARG.Menu.Main
{
    /// <summary>
    /// Finds when a singer's mouth opens for each line of the lyrics and when it closes after it. The chart's own line
    /// markers often cut into the first or the last word.
    /// </summary>
    public static class LoungeLyricLines
    {
        // How far around a line's first and last syllable the mouth may be moving for them
        private const double MAX_LEAD = 1;
        private const double MAX_TAIL = 4;

        // Weights this small look like a closed mouth
        private const float CLOSED = 0.05f;

        private readonly struct MouthSample
        {
            public readonly double Time;
            public readonly float  Openness;

            public MouthSample(double time, float openness)
            {
                Time = time;
                Openness = openness;
            }
        }

        public static (double Start, double End)[] Find(SongChart chart, List<LipsyncEvent> mouthShapes)
        {
            var lines = GetSyllables(chart).Where(syllables => syllables.Count > 0).ToArray();
            var mouth = GetMouthSamples(mouthShapes);

            return lines.Select((syllables, i) =>
            {
                double first = syllables[0].Time;
                double last = syllables[^1].Time;
                double previousLast = i > 0 ? lines[i - 1][^1].Time : double.MinValue;
                double nextFirst = i < lines.Length - 1 ? lines[i + 1][0].Time : double.MaxValue;

                double start = FindMostClosed(mouth, Math.Max(previousLast, first - MAX_LEAD), first).Latest;
                double end = FindMostClosed(mouth, last, Math.Min(nextFirst, last + MAX_TAIL)).Earliest;
                return (start, end);
            }).ToArray();
        }

        private static IEnumerable<List<LyricEvent>> GetSyllables(SongChart chart)
        {
            return chart.Vocals.IsEmpty
                ? chart.Lyrics.Phrases.Select(phrase => phrase.Lyrics)
                : chart.Vocals.Parts[0].NotePhrases.Select(phrase => phrase.Lyrics);
        }

        private static List<MouthSample> GetMouthSamples(List<LipsyncEvent> mouthShapes)
        {
            var weights = new Dictionary<LipsyncEvent.LipsyncType, float>();
            var samples = new List<MouthSample>();
            foreach (var shapesAtOnce in mouthShapes.GroupBy(shape => shape.Time))
            {
                foreach (var shape in shapesAtOnce.Where(shape => !IsNeutral(shape.Type)))
                {
                    weights[shape.Type] = shape.Value;
                }

                samples.Add(new MouthSample(shapesAtOnce.Key, weights.Values.Sum()));
            }

            return samples;
        }

        private static bool IsNeutral(LipsyncEvent.LipsyncType type)
        {
            return type is LipsyncEvent.LipsyncType.Neutral_hi or LipsyncEvent.LipsyncType.Neutral_lo;
        }

        private static (double Earliest, double Latest) FindMostClosed(List<MouthSample> mouth, double from, double to)
        {
            // The mouth keeps the shape it had when the range starts
            int before = mouth.FindLastIndex(sample => sample.Time <= from);
            float smallest = before >= 0 ? Math.Max(mouth[before].Openness, CLOSED) : CLOSED;
            double earliest = from;
            double latest = from;
            bool isAtSmallest = true;

            for (int i = before + 1; i < mouth.Count && mouth[i].Time < to; i++)
            {
                float openness = Math.Max(mouth[i].Openness, CLOSED);
                if (isAtSmallest)
                {
                    latest = mouth[i].Time;
                }

                if (openness < smallest)
                {
                    smallest = openness;
                    earliest = mouth[i].Time;
                }

                isAtSmallest = openness <= smallest;
            }

            return (earliest, isAtSmallest ? to : latest);
        }
    }
}
