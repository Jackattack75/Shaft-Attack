namespace ShaftAttack
{
    /// <summary>
    /// Gradient (Perlin) noise for the Minecraft-style caves (12-03). The caves are made from where noise crosses a
    /// value, and value noise (RockNoise) crosses in blocky, grid-shaped ways; gradient noise gives smooth, round
    /// surfaces. Same integer hash as RockNoise: no tables, no allocations, the same result on every machine (a match's
    /// caves come from one seed, so every player builds the same ones). Plain maths: safe on worker threads.
    /// </summary>
    public static class CaveNoise
    {
        private static int Hash(int x, int y, int z, int seed)
        {
            unchecked
            {
                int h = x * 73856093 ^ y * 19349663 ^ z * 83492791 ^ seed * 15485863;
                h ^= h >> 13;
                h *= 1274126177;
                h ^= h >> 16;
                return h;
            }
        }

        /// <summary>Dot product with one of Perlin's 12 edge directions (16 with repeats).</summary>
        private static float Grad(int h, float x, float y, float z)
        {
            h &= 15;
            float u = h < 8 ? x : y;
            float v = h < 4 ? y : (h == 12 || h == 14 ? x : z);
            return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v);
        }

        private static float Fade(float t) { return t * t * t * (t * (t * 6f - 15f) + 10f); }

        private static int Floor(float v)
        {
            int i = (int)v;
            return v < i ? i - 1 : i;
        }

        /// <summary>Gradient noise, roughly -1..1 (spread about 0.27), 0 on every whole-number point.</summary>
        public static float Noise(float x, float y, float z, int seed)
        {
            int xi = Floor(x), yi = Floor(y), zi = Floor(z);
            float xf = x - xi, yf = y - yi, zf = z - zi;
            float u = Fade(xf), v = Fade(yf), w = Fade(zf);

            float g000 = Grad(Hash(xi, yi, zi, seed), xf, yf, zf);
            float g100 = Grad(Hash(xi + 1, yi, zi, seed), xf - 1f, yf, zf);
            float g010 = Grad(Hash(xi, yi + 1, zi, seed), xf, yf - 1f, zf);
            float g110 = Grad(Hash(xi + 1, yi + 1, zi, seed), xf - 1f, yf - 1f, zf);
            float g001 = Grad(Hash(xi, yi, zi + 1, seed), xf, yf, zf - 1f);
            float g101 = Grad(Hash(xi + 1, yi, zi + 1, seed), xf - 1f, yf, zf - 1f);
            float g011 = Grad(Hash(xi, yi + 1, zi + 1, seed), xf, yf - 1f, zf - 1f);
            float g111 = Grad(Hash(xi + 1, yi + 1, zi + 1, seed), xf - 1f, yf - 1f, zf - 1f);

            float x00 = g000 + (g100 - g000) * u;
            float x10 = g010 + (g110 - g010) * u;
            float x01 = g001 + (g101 - g001) * u;
            float x11 = g011 + (g111 - g011) * u;
            float y0 = x00 + (x10 - x00) * v;
            float y1 = x01 + (x11 - x01) * v;
            return y0 + (y1 - y0) * w;
        }

        /// <summary>A few octaves of Noise added up (each twice as fine and half as strong), still roughly -1..1.</summary>
        public static float Fbm(float x, float y, float z, int seed, int octaves)
        {
            float sum = 0f, amp = 1f, norm = 0f, f = 1f;
            for (int i = 0; i < octaves; i++)
            {
                sum += amp * Noise(x * f, y * f, z * f, seed + i * 1013);
                norm += amp;
                amp *= 0.5f;
                f *= 2.07f;
            }
            return norm > 0f ? sum / norm : 0f;
        }
    }
}
