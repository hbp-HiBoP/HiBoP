using System;
using System.Buffers;
using System.Collections.Generic;
using HBP.Core.Enums;
using HBP.Core.Tools;
using UnityEngine;

namespace HBP.Core.Data
{
    public struct RunningStatistics
    {
        private double m_Mean;
        private double m_SquaredDistanceSum;

        public long Count { get; private set; }
        public float Mean => Count == 0 ? 0f : (float)m_Mean;
        public float StandardDeviation => Count <= 1 ? 0f : (float)Math.Sqrt(m_SquaredDistanceSum / (Count - 1));
        public float StandardError => Count == 0 ? 0f : StandardDeviation / (float)Math.Sqrt(Count);

        public void Add(float value)
        {
            Count++;
            double delta = value - m_Mean;
            m_Mean += delta / Count;
            double deltaAfterMean = value - m_Mean;
            m_SquaredDistanceSum += delta * deltaAfterMean;
        }

        public void Add(IEnumerable<float> values)
        {
            foreach (float value in values)
                Add(value);
        }
    }

    public static class StreamingStatistics
    {
        public static Vector2 CalculateValueLimit(IEnumerable<float[]> series, float zScore = 1.959964f)
        {
            if (series == null)
                throw new ArgumentNullException(nameof(series));

            RunningStatistics statistics = new();
            foreach (float[] values in series)
            {
                if (values == null)
                    continue;
                for (int i = 0; i < values.Length; i++)
                    statistics.Add(values[i]);
            }

            return CalculateValueLimit(statistics, zScore);
        }

        public static Vector2 CalculateValueLimit(RunningStatistics statistics, float zScore = 1.959964f)
        {
            if (statistics.Count == 0)
                return Vector2.zero;

            float standardDeviation = Mathf.Abs(statistics.StandardDeviation);
            if (float.IsNaN(standardDeviation) || float.IsInfinity(standardDeviation))
                standardDeviation = 0;
            float offset = zScore * standardDeviation;
            if (offset == 0)
                offset = 1;
            return new Vector2(statistics.Mean - offset, statistics.Mean + offset);
        }

        public static void Calculate(IReadOnlyList<float[]> series, AveragingType averaging, out float[] values, out float[] standardErrors)
        {
            if (series == null)
                throw new ArgumentNullException(nameof(series));
            if (series.Count == 0)
            {
                values = Array.Empty<float>();
                standardErrors = Array.Empty<float>();
                return;
            }

            int sampleCount = series[0].Length;
            for (int i = 1; i < series.Count; ++i)
            {
                if (series[i].Length != sampleCount)
                    throw new ArgumentException("All series must have the same number of samples.", nameof(series));
            }

            CalculateSamples(series, sampleCount, averaging, out values, out standardErrors);
        }

        /// <summary>
        /// Aggregate event-relative epochs on the fastest input grid, restricted to the
        /// common support so every point has the same contributors and no extrapolation.
        /// </summary>
        public static (float[] Values, float[] SEM, float Start, float End) CalculateAligned(IReadOnlyList<(float[] Values, Frequency Frequency)> epochs, TimeWindow window, AveragingType averaging, TemporalSamplingPolicy sampling)
        {
            if (epochs == null)
                throw new ArgumentNullException(nameof(epochs));

            Frequency target = null;
            foreach (var epoch in epochs)
            {
                if (epoch.Frequency == null || epoch.Frequency.Value <= 0)
                    throw new ArgumentException("Epoch frequencies must be positive.", nameof(epochs));
                if (target == null || epoch.Frequency.Value > target.Value)
                    target = epoch.Frequency;
            }

            if (target == null)
                return (Array.Empty<float>(), Array.Empty<float>(), 0f, 0f);

            int first = int.MinValue;
            int last = int.MaxValue;
            float[][] series = new float[epochs.Count][];
            SampleGrid[] grids = new SampleGrid[epochs.Count];
            for (int i = 0; i < epochs.Count; ++i)
            {
                var (samples, frequency) = epochs[i];
                int start = frequency.ConvertToCeiledNumberOfSamples(window.Start);
                int end = Math.Min(start + samples.Length - 1, frequency.ConvertToFlooredNumberOfSamples(window.End));
                first = Math.Max(first, (int)Math.Ceiling((double)start * target.Value / frequency.Value));
                last = Math.Min(last, (int)Math.Floor((double)end * target.Value / frequency.Value));
                series[i] = samples;
                grids[i] = new SampleGrid(start, frequency.Value, target.Value, sampling);
            }

            if (last < first)
                return (Array.Empty<float>(), Array.Empty<float>(), 0f, 0f);

            CalculateSamples(series, last - first + 1, averaging, out float[] values, out float[] sem, grids, first);
            return (values, sem, target.ConvertNumberOfSamplesToMilliseconds(first), target.ConvertNumberOfSamplesToMilliseconds(last));
        }

        private readonly struct SampleGrid
        {
            private readonly int m_First;
            private readonly int m_Rate;
            private readonly int m_TargetRate;
            private readonly TemporalSamplingPolicy m_Sampling;

            public SampleGrid(int first, int rate, int targetRate, TemporalSamplingPolicy sampling)
            {
                m_First = first;
                m_Rate = rate;
                m_TargetRate = targetRate;
                m_Sampling = sampling;
            }

            public float Read(float[] samples, int tick)
            {
                if (m_Rate == m_TargetRate)
                    return samples[tick - m_First];

                // Map absolute event-relative ticks, not the normalized array position.
                double position = (double)tick * m_Rate / m_TargetRate - m_First;
                if (m_Sampling == TemporalSamplingPolicy.Round)
                    return samples[(int)Math.Round(position)];
                int lower = (int)Math.Floor(position);
                if (m_Sampling == TemporalSamplingPolicy.Floor || position == lower)
                    return samples[lower];
                return Mathf.Lerp(samples[lower], samples[lower + 1], (float)(position - lower));
            }
        }

        private static void CalculateSamples(IReadOnlyList<float[]> series, int sampleCount, AveragingType averaging, out float[] values, out float[] standardErrors, SampleGrid[] grids = null, int first = 0)
        {
            values = new float[sampleCount];
            standardErrors = new float[sampleCount];
            float[] medianBuffer = averaging == AveragingType.Median ? ArrayPool<float>.Shared.Rent(series.Count) : null;
            try
            {
                for (int sample = 0; sample < sampleCount; ++sample)
                {
                    RunningStatistics statistics = new();
                    for (int seriesIndex = 0; seriesIndex < series.Count; ++seriesIndex)
                    {
                        float[] samples = series[seriesIndex];
                        float value = grids == null ? samples[sample] : grids[seriesIndex].Read(samples, first + sample);
                        statistics.Add(value);
                        if (medianBuffer != null)
                            medianBuffer[seriesIndex] = value;
                    }

                    values[sample] = averaging == AveragingType.Median ? Median(medianBuffer, series.Count) : statistics.Mean;
                    standardErrors[sample] = statistics.StandardError;
                }
            }
            finally
            {
                if (medianBuffer != null)
                    ArrayPool<float>.Shared.Return(medianBuffer);
            }
        }

        public static float Median(float[] buffer, int count)
        {
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
            if (count <= 0 || count > buffer.Length)
                throw new ArgumentOutOfRangeException(nameof(count));

            int middle = count / 2;
            float upper = Select(buffer, count, middle);
            if (count % 2 != 0)
                return upper;

            float lower = buffer[0];
            for (int i = 1; i < middle; ++i)
            {
                if (buffer[i].CompareTo(lower) > 0)
                    lower = buffer[i];
            }

            return (lower + upper) * 0.5f;
        }

        private static float Select(float[] buffer, int count, int target)
        {
            int left = 0;
            int right = count - 1;
            while (left < right)
            {
                int pivot = Partition(buffer, left, right, left + ((right - left) >> 1));
                if (pivot == target)
                    break;
                if (target < pivot) right = pivot - 1;
                else left = pivot + 1;
            }

            return buffer[target];
        }

        private static int Partition(float[] buffer, int left, int right, int pivotIndex)
        {
            float pivot = buffer[pivotIndex];
            Swap(buffer, pivotIndex, right);
            int store = left;
            for (int i = left; i < right; ++i)
            {
                if (buffer[i].CompareTo(pivot) <= 0)
                    Swap(buffer, store++, i);
            }

            Swap(buffer, store, right);
            return store;
        }

        private static void Swap(float[] buffer, int left, int right)
        {
            if (left == right) return;
            (buffer[left], buffer[right]) = (buffer[right], buffer[left]);
        }

        public static int Median(int[] buffer, int count)
        {
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
            if (count <= 0 || count > buffer.Length)
                throw new ArgumentOutOfRangeException(nameof(count));

            Array.Sort(buffer, 0, count);
            int middle = count / 2;
            return count % 2 == 0 ? (buffer[middle - 1] + buffer[middle]) / 2 : buffer[middle];
        }
    }
}
