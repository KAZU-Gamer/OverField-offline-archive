namespace OverFieldOffline.Core;

/// <summary>The height of the ground under a point, from the collision surfaces of the installed game (TerrainReader). Units: cm.</summary>
public sealed class Ground
{
    const float Cell = 4; // m
    readonly float[] _v;
    readonly Dictionary<(int, int), List<int>> _cells = new();

    public Ground(float[] triangles)
    {
        _v = triangles;
        for (int i = 0; i + 8 < _v.Length; i += 9)
        {
            float x0 = Math.Min(_v[i], Math.Min(_v[i + 3], _v[i + 6])), x1 = Math.Max(_v[i], Math.Max(_v[i + 3], _v[i + 6]));
            float z0 = Math.Min(_v[i + 2], Math.Min(_v[i + 5], _v[i + 8])), z1 = Math.Max(_v[i + 2], Math.Max(_v[i + 5], _v[i + 8]));
            if ((x1 - x0) * (z1 - z0) < 1e-4f || !Walkable(i)) continue;
            for (int a = (int)MathF.Floor(x0 / Cell); a <= (int)MathF.Floor(x1 / Cell); a++)
                for (int b = (int)MathF.Floor(z0 / Cell); b <= (int)MathF.Floor(z1 / Cell); b++)
                {
                    if (!_cells.TryGetValue((a, b), out var l)) _cells[(a, b)] = l = new();
                    l.Add(i);
                }
        }
    }

    /// <summary>Not steeper than about 60 degrees.</summary>
    bool Walkable(int i)
    {
        double ax = _v[i + 3] - _v[i], ay = _v[i + 4] - _v[i + 1], az = _v[i + 5] - _v[i + 2];
        double bx = _v[i + 6] - _v[i], by = _v[i + 7] - _v[i + 1], bz = _v[i + 8] - _v[i + 2];
        double nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx;
        return Math.Abs(ny) >= 0.5 * Math.Sqrt(nx * nx + ny * ny + nz * nz);
    }

    /// <summary>The highest surface a step can reach from this height (up 60 cm, down 400 cm); null when there is none.</summary>
    public double? Height(double xCm, double zCm, double yCm)
    {
        double x = xCm / 100, z = zCm / 100, y = yCm / 100; double? best = null;
        if (!_cells.TryGetValue(((int)Math.Floor(x / Cell), (int)Math.Floor(z / Cell)), out var l)) return null;
        foreach (var i in l)
        {
            double x1 = _v[i], z1 = _v[i + 2], x2 = _v[i + 3], z2 = _v[i + 5], x3 = _v[i + 6], z3 = _v[i + 8];
            double d = (z2 - z3) * (x1 - x3) + (x3 - x2) * (z1 - z3);
            if (Math.Abs(d) < 1e-9) continue;
            double a = ((z2 - z3) * (x - x3) + (x3 - x2) * (z - z3)) / d, b = ((z3 - z1) * (x - x3) + (x1 - x3) * (z - z3)) / d, c = 1 - a - b;
            if (a < -1e-6 || b < -1e-6 || c < -1e-6) continue;
            double h = a * _v[i + 1] + b * _v[i + 4] + c * _v[i + 7];
            if (h <= y + 0.6 && h >= y - 4 && (best == null || h > best)) best = h;
        }
        return best * 100;
    }
}
