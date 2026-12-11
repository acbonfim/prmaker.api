using solvace.executionplans.domain.Entities;
using Xunit;

namespace solvace.executionplans.tests;

/// <summary>0132: código para conferir, estados e validade do pareamento da máquina.</summary>
public class ExecutorPairing0132Tests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Code_has_8_unambiguous_chars_and_typed_variants_normalize()
    {
        for (var i = 0; i < 200; i++)
        {
            var code = ExecutionPairing.NewUserCode();
            Assert.Matches("^[BCDFGHJKLMNPQRSTVWXZ2-9]{4}-[BCDFGHJKLMNPQRSTVWXZ2-9]{4}$", code);
        }
        Assert.Equal("BCDF-2345", ExecutionPairing.NormalizeUserCode(" bcdf 2345 "));
        Assert.Equal("BCDF-2345", ExecutionPairing.NormalizeUserCode("BCDF2345"));
        Assert.Null(ExecutionPairing.NormalizeUserCode("BCDF-234"));
        Assert.Null(ExecutionPairing.NormalizeUserCode("BCDF-2340")); // 0 não existe no alfabeto
        Assert.Null(ExecutionPairing.NormalizeUserCode(null));
    }

    [Fact]
    public void Approve_once_and_only_while_pending_and_in_time()
    {
        var p = new ExecutionPairing("BCDF-2345", "hash", "mac-de-ana", "MacBook da Ana", "macOS", "arm64", "1.22.0", "1.2.3.4", Now);
        Assert.Equal("pending", p.EffectiveStatus(Now.AddMinutes(14)));
        Assert.Equal("expired", p.EffectiveStatus(Now.AddMinutes(15)));
        p.Approve(Guid.NewGuid(), "Ana", "[]", Guid.NewGuid(), Now.AddMinutes(1));
        Assert.Equal("approved", p.Status);
        Assert.Throws<DomainException>(() => p.Deny(Guid.NewGuid(), "Ana", Now.AddMinutes(2)));
        p.MarkUsed();
        Assert.Equal("used", p.Status);
        Assert.Null(p.ClaimsJson);

        var late = new ExecutionPairing("BCDF-2346", "hash", "pc", null, null, null, null, null, Now);
        Assert.Equal("pc", late.Name);
        Assert.Throws<DomainException>(() => late.Approve(Guid.NewGuid(), "Ana", "[]", Guid.NewGuid(), Now.AddMinutes(16)));
    }
}
