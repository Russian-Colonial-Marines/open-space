namespace Content.Arcane.Client.DetectiveBoard;

/// <summary>
/// A thread in screen pixels. The pointer and the renderer use the same polyline, even while dragging.
/// </summary>
internal readonly struct BoardThread
{
    internal const int MaxSegments = 24;
    internal readonly int Segments;
    private readonly Vector2 _start;
    private readonly Vector2 _delta;
    private readonly float _sag;

    internal BoardThread(Vector2 start, Vector2 end, float scale)
    {
        _start = start;
        _delta = end - start;
        // A vertical thread is taut. Limit sag for long spans and let short threads hang almost straight.
        var span = MathF.Abs(_delta.X);
        _sag = MathF.Min(28 * scale, span * 0.06f);
        Segments = Math.Clamp((int) MathF.Ceiling(span / 24), 4, MaxSegments);
    }

    internal Vector2 Point(int index)
    {
        var t = (float) index / Segments;
        return _start + _delta * t + Vector2.UnitY * (4 * _sag * t * (1 - t));
    }

    internal float DistanceSquared(Vector2 point)
    {
        var best = float.MaxValue;
        var start = _start;
        for (var i = 1; i <= Segments; i++)
        {
            var end = Point(i);
            var delta = end - start;
            var length = delta.LengthSquared();
            var t = length == 0 ? 0 : Math.Clamp(Vector2.Dot(point - start, delta) / length, 0, 1);
            best = MathF.Min(best, Vector2.DistanceSquared(point, start + t * delta));
            start = end;
        }

        return best;
    }

    internal void Draw(DrawingHandleScreen handle, Texture white, DrawVertexUV2DColor[] vertices, Color color, float radius)
    {
        if (_delta.LengthSquared() < 1)
            return;

        var ink = Color.FromSrgb(color * handle.Modulate);
        var edge = ink.WithAlpha(0f);
        // Three connected strips: a solid cord and a one-pixel alpha falloff on each side.
        var n = 0;
        for (var i = 0; i <= Segments; i++)
        {
            var center = Point(i);
            var tangent = _delta + Vector2.UnitY * (4 * _sag * (1 - 2f * i / Segments));
            var normal = Vector2.Normalize(new Vector2(-tangent.Y, tangent.X));
            vertices[n++] = new DrawVertexUV2DColor(center - normal * (radius + 1), edge);
            vertices[n++] = new DrawVertexUV2DColor(center - normal * radius, ink);
            vertices[n++] = new DrawVertexUV2DColor(center + normal * radius, ink);
            vertices[n++] = new DrawVertexUV2DColor(center + normal * (radius + 1), edge);
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, white, Indices.AsSpan(0, Segments * 18), vertices.AsSpan(0, n));
    }

    private static readonly ushort[] Indices = BuildIndices();

    private static ushort[] BuildIndices()
    {
        var indices = new ushort[MaxSegments * 18];
        var n = 0;
        for (var row = 0; row < MaxSegments; row++)
        {
            for (var strip = 0; strip < 3; strip++)
            {
                var a = (ushort) (row * 4 + strip);
                indices[n++] = a;
                indices[n++] = (ushort) (a + 1);
                indices[n++] = (ushort) (a + 4);
                indices[n++] = (ushort) (a + 4);
                indices[n++] = (ushort) (a + 1);
                indices[n++] = (ushort) (a + 5);
            }
        }

        return indices;
    }
}
