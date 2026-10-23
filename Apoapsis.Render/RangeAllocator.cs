namespace Apoapsis.Render;

/// <summary>
/// Allocateur de plages contiguës dans une arène de <c>capacity</c> éléments
/// (premier ajustement, fusion des trous voisins à la libération). Sert à ranger
/// les maillages des tronçons de terrain dans un seul vertex/index buffer.
/// </summary>
public sealed class RangeAllocator
{
    // Trous triés par début, jamais adjacents (toujours fusionnés).
    private readonly List<(int Start, int Length)> _free;

    public RangeAllocator(int capacity)
    {
        Capacity = capacity;
        _free = [(0, capacity)];
        FreeCount = capacity;
    }

    public int Capacity { get; }

    /// <summary>Éléments libres au total (fragmentation comprise).</summary>
    public int FreeCount { get; private set; }

    /// <summary>Nombre de trous (mesure de fragmentation).</summary>
    public int HoleCount => _free.Count;

    /// <summary>Début d'une plage de <paramref name="count"/> éléments, ou −1 si aucun trou ne suffit.</summary>
    public int Allocate(int count)
    {
        if (count <= 0)
            return -1;

        for (var i = 0; i < _free.Count; i++)
        {
            var (start, length) = _free[i];
            if (length < count)
                continue;

            if (length == count)
                _free.RemoveAt(i);
            else
                _free[i] = (start + count, length - count);

            FreeCount -= count;
            return start;
        }

        return -1;
    }

    /// <summary>Rend une plage allouée par <see cref="Allocate"/>.</summary>
    public void Free(int start, int count)
    {
        if (count <= 0)
            return;

        // Premier trou situé après la plage rendue.
        int lo = 0, hi = _free.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            if (_free[mid].Start < start)
                lo = mid + 1;
            else
                hi = mid;
        }

        var end = start + count;
        var mergePrev = lo > 0 && _free[lo - 1].Start + _free[lo - 1].Length == start;
        var mergeNext = lo < _free.Count && _free[lo].Start == end;

        if (mergePrev && mergeNext)
        {
            _free[lo - 1] = (_free[lo - 1].Start, _free[lo - 1].Length + count + _free[lo].Length);
            _free.RemoveAt(lo);
        }
        else if (mergePrev)
            _free[lo - 1] = (_free[lo - 1].Start, _free[lo - 1].Length + count);
        else if (mergeNext)
            _free[lo] = (start, _free[lo].Length + count);
        else
            _free.Insert(lo, (start, count));

        FreeCount += count;
    }
}
