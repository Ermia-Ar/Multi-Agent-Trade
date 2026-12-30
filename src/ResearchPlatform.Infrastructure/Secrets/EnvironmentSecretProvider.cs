using ResearchPlatform.Application.Ports;

namespace ResearchPlatform.Infrastructure.Secrets;

/// <summary>
/// Reads runtime secrets strictly from process environment variables without logging values.
/// </summary>
public sealed class EnvironmentSecretProvider : ISecretProvider
{
    public string? GetSecret(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Secret variable name cannot be null, empty, or whitespace.", nameof(name));
        }

        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public string GetRequiredSecret(string name)
    {
        var value = GetSecret(name);
        if (value is null)
        {
            throw new InvalidOperationException($"Required environment variable '{name}' is not set or is empty.");
        }

        return value;
    }
}
