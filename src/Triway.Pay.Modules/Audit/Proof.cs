using System.Collections.Immutable;

namespace Triway.Pay.Modules.Audit;

public sealed record Proof(string Kind, int Position, int Size, ImmutableArray<string> Nodes)
{
    internal const string Inclusion = "inclusion";
    internal const string Consistency = "consistency";
    private const int MaxNodes = sizeof(int) * 8;

    private bool WellFormed => Position >= 0 && Position <= Size && !Nodes.IsDefault
        && Nodes.Length <= MaxNodes && Nodes.All(MerkleHash.Valid);

    public byte[] Encode()
    {
        if (!WellFormed || Kind is not (Inclusion or Consistency) || Kind == Inclusion && Position == Size)
            throw new ArgumentException("Invalid proof.");
        string nodes = string.Join(",", Nodes.Select(Canonical.Quote));
        return Canonical.Encode($$"""{"formatVersion":{{Canonical.Version}},"kind":"{{Kind}}","nodes":[{{nodes}}],"position":{{Position}},"size":{{Size}}}""");
    }

    public static bool TryRead(ReadOnlySpan<byte> bytes, out Proof? proof)
    {
        proof = Canonical.Read<Proof>(bytes, p => p.Encode());
        return proof != null;
    }

    public bool VerifyInclusion(ReadOnlySpan<byte> leaf, string root) =>
        Kind == Inclusion && WellFormed && Position < Size &&
        Fold(Position, MerkleHash.Leaf(leaf), root, null);

    public bool VerifyConsistency(string previousRoot, string root)
    {
        if (Kind != Consistency || !WellFormed || !MerkleHash.Valid(previousRoot) || !MerkleHash.Valid(root))
            return false;
        if (Position == Size)
            return Nodes.IsEmpty && MerkleHash.Matches(previousRoot, root)
                && (Size != 0 || MerkleHash.Matches(MerkleHash.Empty, root));
        if (Position == 0)
            return Nodes.IsEmpty && MerkleHash.Matches(MerkleHash.Empty, previousRoot);
        return Fold(Position - 1, previousRoot, root, previousRoot);
    }

    // RFC 9162 2.1.3.2 and 2.1.4.2. Only siblings on the left extend both roots.
    private bool Fold(int index, string seed, string root, string? previousRoot)
    {
        int last = Size - 1;
        int cursor = 0;
        if (previousRoot != null)
        {
            while ((index & 1) == 1)
            {
                index >>= 1;
                last >>= 1;
            }
            if (index != 0)
            {
                if (Nodes.IsEmpty)
                    return false;
                seed = Nodes[cursor++];
            }
        }

        string prefix = seed;
        string current = seed;
        for (; cursor < Nodes.Length; cursor++)
        {
            if (last == 0)
                return false;
            string sibling = Nodes[cursor];
            if ((index & 1) == 1 || index == last)
            {
                current = MerkleHash.Parent(sibling, current);
                if (previousRoot != null)
                    prefix = MerkleHash.Parent(sibling, prefix);
                while (index != 0 && (index & 1) == 0)
                {
                    index >>= 1;
                    last >>= 1;
                }
            }
            else
                current = MerkleHash.Parent(current, sibling);
            index >>= 1;
            last >>= 1;
        }
        return last == 0 && MerkleHash.Matches(current, root)
            && (previousRoot == null || MerkleHash.Matches(prefix, previousRoot));
    }
}
