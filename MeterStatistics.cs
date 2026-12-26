using System;

namespace Radiance
{
    internal static class MeterStatistics
    {
        // Select the same rank as a full sort. Group equal samples together
        // so large regions of black sky or clipped white are cheap.
        internal static float Percentile99(float[] values, int count)
        {
            int rank = Math.Max(0, (int)Math.Round(count * 0.99f) - 1);
            int lo = 0, hi = count - 1;
            for (int pass = 0; pass < 24 && hi - lo > 16; pass++)
            {
                float pivot = values[(lo + hi) / 2];
                int left = lo, right = hi, i = lo;
                while (i <= right)
                {
                    float value = values[i];
                    if (value < pivot)
                    {
                        values[i++] = values[left];
                        values[left++] = value;
                    }
                    else if (value > pivot)
                    {
                        values[i] = values[right];
                        values[right--] = value;
                    }
                    else i++;
                }
                if (rank < left) hi = left - 1;
                else if (rank > right) lo = right + 1;
                else return pivot;
            }
            Array.Sort(values, lo, hi - lo + 1);
            return values[rank];
        }
    }
}
