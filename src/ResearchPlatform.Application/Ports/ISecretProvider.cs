namespace ResearchPlatform.Application.Ports;

/// <summary>
/// Port for retrieving runtime secrets from outside source code and logs.
/// </summary>
public interface ISecretProvider
{
    string? GetSecret(string name);

    string GetRequiredSecret(string name);
}
