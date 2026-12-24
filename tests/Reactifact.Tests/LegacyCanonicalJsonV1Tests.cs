using Reactifact;
using Reactifact.Support;

namespace Reactifact.Tests;

public class LegacyCanonicalJsonV1Tests
{
    private sealed record LegacyDecision(string OrderId, double Amount, string Currency);

    [Fact]
    public void Legacy_Canonical_Json_V1_Vector_Is_Frozen()
    {
        var decision = new LegacyDecision("ORD-1042", 89.0, "USD");
        Assert.Equal("reactifact-canonical-v1", LegacyCanonicalJsonV1.CanonicalizationVersion);
        Assert.Equal(
            """{"amount":89,"currency":"USD","orderId":"ORD-1042"}""",
            LegacyCanonicalJsonV1.CanonicalJsonV1(decision));
        Assert.Equal(
            "9b2f1400d70ed377623589ad1ae710a9cc045d8bdac21dc9d9345b19415c5eb1",
            LegacyCanonicalJsonV1.DataHash(decision));
        Assert.Equal(LegacyCanonicalJsonV1.DataHash(decision), Audit.DataHash(decision));
    }
}
