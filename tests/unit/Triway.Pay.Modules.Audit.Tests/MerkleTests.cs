namespace Triway.Pay.Modules.Audit.Tests;

public sealed class MerkleTests
{
    private static string[] Decode(string paths, int position) =>
        paths.Split('|')[position].Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(id => Vector.Hashes[int.Parse(id)]).ToArray();

    private static MerkleTree FullTree()
    {
        var tree = new MerkleTree();
        foreach (var leaf in Vector.Leaves)
            tree.Append(Convert.FromHexString(leaf));
        return tree;
    }

    public static TheoryData<int> Sizes => new(Enumerable.Range(0, Vector.Rows.Length));
    public static TheoryData<int> NonEmptySizes => new(Enumerable.Range(1, Vector.Leaves.Length));

    [Theory]
    [MemberData(nameof(Sizes))]
    public void HistoricalRootAndEveryPrefixMatchReference(int n)
    {
        var tree = FullTree();
        var row = Vector.Rows[n];
        Assert.Equal(row.Root, tree.Root(n));
        for (int m = 0; m <= n; m++)
        {
            var proof = tree.Consistency(m, n);
            Assert.Equal(Decode(row.Consistency, m), proof.Nodes.ToArray());
            Assert.True(proof.VerifyConsistency(Vector.Rows[m].Root, row.Root), $"m={m}, n={n}");
        }
    }

    [Theory]
    [MemberData(nameof(NonEmptySizes))]
    public void EveryInclusionPathMatchesReference(int n)
    {
        var tree = FullTree();
        var row = Vector.Rows[n];
        for (int i = 0; i < n; i++)
        {
            var proof = tree.Inclusion(i, n);
            Assert.Equal(Decode(row.Inclusion, i), proof.Nodes.ToArray());
            Assert.True(proof.VerifyInclusion(Convert.FromHexString(Vector.Leaves[i]), row.Root), $"i={i}, n={n}");
        }
    }

    [Theory]
    [MemberData(nameof(NonEmptySizes))]
    public void NoInclusionProofSurvivesAnyNodeAlterationOrWrongPosition(int n)
    {
        var tree = FullTree();
        var root = Vector.Rows[n].Root;
        for (int i = 0; i < n; i++)
        {
            var proof = tree.Inclusion(i, n);
            var leaf = Convert.FromHexString(Vector.Leaves[i]);
            Assert.True(proof.VerifyInclusion(leaf, root));
            for (int node = 0; node < proof.Nodes.Length; node++)
            {
                var altered = proof.Nodes.SetItem(node, Flip(proof.Nodes[node]));
                Assert.False((proof with { Nodes = altered }).VerifyInclusion(leaf, root), $"i={i}, n={n}, node={node}");
            }
            for (int other = 0; other < n; other++)
                if (other != i)
                    Assert.False((proof with { Position = other }).VerifyInclusion(leaf, root), $"i={i}, other={other}, n={n}");
        }
    }

    [Theory]
    [MemberData(nameof(NonEmptySizes))]
    public void NoConsistencyProofSurvivesAnyNodeAlteration(int n)
    {
        var tree = FullTree();
        for (int m = 1; m < n; m++)
        {
            var proof = tree.Consistency(m, n);
            for (int node = 0; node < proof.Nodes.Length; node++)
            {
                var altered = proof.Nodes.SetItem(node, Flip(proof.Nodes[node]));
                Assert.False((proof with { Nodes = altered }).VerifyConsistency(Vector.Rows[m].Root, Vector.Rows[n].Root),
                    $"m={m}, n={n}, node={node}");
            }
        }
    }

    private static string Flip(string hex)
    {
        var bytes = Convert.FromHexString(hex);
        bytes[^1] ^= 0x01;
        return Convert.ToHexStringLower(bytes);
    }

    [Fact]
    public void PublicCertificateTransparencyRoots()
    {
        // https://github.com/google/certificate-transparency/blob/master/python/ct/crypto/merkle_test.py
        string[] roots =
        [
            "6e340b9cffb37a989ca544e6bb780a2c78901d3fb33738768511a30617afa01d",
            "fac54203e7cc696cf0dfcb42c92a1d9dbaf70ad9e621f4bd8d98662f00e3c125",
            "aeb6bcfe274b70a14fb067a5e5578264db0fa9b51af5e0ba159158f329e06e77",
            "d37ee418976dd95753c1c73862b9398fa2a2cf9b4ff0fdfe8b30cd95209614b7",
            "4e3bbb1f7b478dcfe71fb631631519a3bca12c9aefca1612bfce4c13a86264d4",
            "76e67dadbcdf1e10e1b74ddc608abd2f98dfb16fbce75277b5232a127f2087ef",
            "ddb89be403809e325750d3d263cd78929c2942b7942a34b77e122c9594a74c8c",
            "5dc9da79a70659a9ad559cb701ded9a2ab9d823aad2f4960cfe370eff4604328"
        ];
        var tree = new MerkleTree();
        for (int i = 0; i < roots.Length; i++)
        {
            tree.Append(Convert.FromHexString(i == 7 ? "606162636465666768696a6b6c6d6e6f" : Vector.Leaves[i]));
            Assert.Equal(roots[i], tree.Root(i + 1));
        }
    }

    [Fact]
    public void RejectsWrongPositionSizeAndNonMinimalPaths()
    {
        var tree = new MerkleTree();
        tree.Append("a"u8);
        tree.Append("b"u8);
        tree.Append("c"u8);
        var root = tree.Root(3);
        var p = tree.Inclusion(0, 3);
        Assert.False(p.VerifyInclusion("b"u8, root));
        Assert.False(tree.Inclusion(1, 3).VerifyInclusion("a"u8, root));
        Assert.False(tree.Inclusion(0, 2).VerifyInclusion("a"u8, root));
        Assert.False((p with { Position = 3 }).VerifyInclusion("a"u8, root));
        Assert.False((p with { Nodes = p.Nodes.RemoveAt(0) }).VerifyInclusion("a"u8, root));
        Assert.False((p with { Nodes = p.Nodes.Add(root) }).VerifyInclusion("a"u8, root));
        var c = tree.Consistency(1, 3);
        Assert.False((c with { Nodes = c.Nodes.RemoveAt(0) }).VerifyConsistency(tree.Root(1), root));
        Assert.False((c with { Nodes = c.Nodes.Add(root) }).VerifyConsistency(tree.Root(1), root));
        Assert.False(c.VerifyConsistency(tree.Root(2), root));
        Assert.False(tree.Consistency(0, 3).VerifyConsistency(root, root));
        Assert.Throws<ArgumentOutOfRangeException>(() => tree.Root(4));
        Assert.Throws<ArgumentOutOfRangeException>(() => tree.Root(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => tree.Inclusion(-1, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => tree.Inclusion(3, 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => tree.Consistency(3, 2));
    }
}
