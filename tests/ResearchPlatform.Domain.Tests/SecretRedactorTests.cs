using ResearchPlatform.Domain.Common;

namespace ResearchPlatform.Domain.Tests;

public sealed class SecretRedactorTests
{
    [Fact]
    public void Redact_ReplacesSingleSecretWithPlaceholder()
    {
        var result = SecretRedactor.Redact("Authorization: Bearer sk-12345", ["sk-12345"]);

        Assert.Equal("Authorization: Bearer [REDACTED]", result);
    }

    [Fact]
    public void Redact_ReplacesMultipleOccurrencesAndMultipleSecrets()
    {
        var result = SecretRedactor.Redact(
            "key1=alpha, key2=beta, repeat=alpha",
            ["alpha", "beta"]);

        Assert.Equal("key1=[REDACTED], key2=[REDACTED], repeat=[REDACTED]", result);
    }

    [Fact]
    public void Redact_PrefersLongestSecretForOverlappingValues()
    {
        var result = SecretRedactor.Redact(
            "full=secret-token-extended short=secret-token",
            ["secret", "secret-token", "secret-token-extended"]);

        Assert.Equal("full=[REDACTED] short=[REDACTED]", result);
    }

    [Fact]
    public void Redact_IgnoresNullEmptyAndWhitespaceSecrets()
    {
        const string input = "hello world   foo";

        var result = SecretRedactor.Redact(input, [null, "", "   ", "\t"]);

        Assert.Equal(input, result);
    }

    [Fact]
    public void Redact_HandlesNullSecretsAndEmptyInput()
    {
        Assert.Equal("unchanged", SecretRedactor.Redact("unchanged", null));
        Assert.Equal("", SecretRedactor.Redact("", ["secret"]));
        Assert.Null(SecretRedactor.Redact(null!, ["secret"]));
    }
}
