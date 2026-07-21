namespace PortableAgent.Core;

/// <summary>Applies the three values required by an OpenAI-compatible API.</summary>
public static class ApiConfigurationWizard
{
    public static void Configure(AgentConfig config, Func<string, string?> ask)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(ask);

        var baseUrl = ask($"Base URL [{config.BaseUrl}]: ");
        if (!string.IsNullOrWhiteSpace(baseUrl))
        {
            config.BaseUrl = baseUrl.Trim().TrimStart('\uFEFF').Trim().TrimEnd('/');
        }

        var apiKey = ask("API Key [keep existing]: ");
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            config.ApiKey = apiKey.Trim();
        }

        var model = ask($"Model [{config.Model}]: ");
        if (!string.IsNullOrWhiteSpace(model))
        {
            config.Model = model.Trim();
        }
    }
}
