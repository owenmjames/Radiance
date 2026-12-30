namespace Radiance
{
    internal static class ReflectedCap
    {
        // Sine of the visible half-angle. A camera in a valley can be
        // below the local body's reference radius and still see ground
        // across the lower hemisphere. Keep the remote overlap guard.
        internal static float SinRadius(float radius, float distance, bool local)
        {
            if (!(distance > 1f) || !(radius > 0f)) return 0f;
            if (!local && distance <= radius * 1.0001f) return 0f;
            return distance <= radius ? 1f : radius / distance;
        }
    }
}
