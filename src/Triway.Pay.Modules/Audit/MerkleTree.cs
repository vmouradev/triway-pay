using System.Numerics;

namespace Triway.Pay.Modules.Audit;

public sealed class MerkleTree
{
    private readonly Dictionary<(int Start, int Width), string> _perfect = [];
    public int Count { get; private set; }

    public void Append(ReadOnlySpan<byte> leaf)
    {
        int end = checked(Count + 1);
        _perfect.Add((Count, 1), MerkleHash.Leaf(leaf));
        for (int half = 1; half <= end / 2 && end % (2 * half) == 0; half *= 2)
        {
            int start = end - 2 * half;
            _perfect.Add((start, 2 * half), MerkleHash.Parent(_perfect[(start, half)], _perfect[(end - half, half)]));
        }
        Count = end;
    }

    public string Root(int size)
    {
        CheckSize(size);
        return size == 0 ? MerkleHash.Empty : Range(0, size);
    }

    private void CheckSize(int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, Count);
    }

    private static int Split(int width) => 1 << BitOperations.Log2((uint)(width - 1));

    private string Range(int start, int width)
    {
        if (_perfect.TryGetValue((start, width), out var hash))
            return hash;
        int left = Split(width);
        return MerkleHash.Parent(Range(start, left), Range(start + left, width - left));
    }

    public Proof Inclusion(int index, int size)
    {
        CheckSize(size);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, size);
        return new(Proof.Inclusion, index, size, [.. Path(0, size, index, false, true)]);
    }

    public Proof Consistency(int previousSize, int size)
    {
        CheckSize(size);
        ArgumentOutOfRangeException.ThrowIfNegative(previousSize);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(previousSize, size);
        return new(Proof.Consistency, previousSize, size,
            previousSize == 0 ? [] : [.. Path(0, size, previousSize - 1, true, true)]);
    }

    // SUBPROOF follows the last leaf of the prefix, stopping at a complete prefix range.
    private IEnumerable<string> Path(int start, int width, int index, bool consistency, bool known)
    {
        if (consistency ? index == width - 1 : width == 1)
        {
            if (!known)
                yield return Range(start, width);
            yield break;
        }

        int left = Split(width);
        if (index < left)
        {
            foreach (var node in Path(start, left, index, consistency, known))
                yield return node;
            yield return Range(start + left, width - left);
        }
        else
        {
            foreach (var node in Path(start + left, width - left, index - left, consistency, !consistency))
                yield return node;
            yield return Range(start, left);
        }
    }
}
