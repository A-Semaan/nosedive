using Nosedive.Core.Protocol;

namespace Nosedive.Core.Tests;

public sealed class OwnerProofTests
{
    private const string Token = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Nonce = "NNNNNNNNNNNNNNNNNNNNNNNNNNNNNNNN";

    [Fact]
    public void Matches_the_python_brain()
    {
        // hmac.new(token, b"freefall owner app\n" + nonce, sha256) in src/freefall/server/__init__.py
        Assert.Equal("0ee14b95f05886ae407a8327fd6d58b867f2a7ffedd390ac8135ec01c14e1d60", OwnerProof.AppProof(Token, Nonce));
        Assert.Equal("cacc6eb53d9f48d13580131b7186ecdd2319c01be9e8c2cbd2b36aed92ee36db", OwnerProof.BrainProof(Token, Nonce));
    }

    [Fact]
    public void Verifies_only_the_brain_role()
    {
        Assert.True(OwnerProof.VerifyBrain(Token, Nonce, OwnerProof.BrainProof(Token, Nonce)));
        Assert.False(OwnerProof.VerifyBrain(Token, Nonce, OwnerProof.AppProof(Token, Nonce)), "the app's own proof replayed back");
        Assert.False(OwnerProof.VerifyBrain(Token, Nonce, null));
    }

    [Fact]
    public void Tokens_and_nonces_fit_the_schema()
    {
        Assert.Matches("^[A-Za-z0-9]{32,128}$", OwnerProof.NewNonce());
        Assert.True(OwnerProof.NewToken().Length >= 32);
        Assert.NotEqual(OwnerProof.NewNonce(), OwnerProof.NewNonce());
    }
}
