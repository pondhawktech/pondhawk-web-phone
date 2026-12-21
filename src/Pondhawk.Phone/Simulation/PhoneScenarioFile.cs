// Copyright (c) Pond Hawk Technologies Inc. All rights reserved.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pondhawk.Phone.Simulation;

/// <summary>
/// Reads and writes scenarios as JSON, so a demo or a QA script is data rather than code.
/// </summary>
/// <remarks>
/// Enumerations are written by name and durations as readable timespans, because the point of the
/// file format is that somebody who is not a developer can open it, understand it, and change a
/// number.
/// </remarks>
internal static class PhoneScenarioFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Parses a scenario.</summary>
    /// <param name="json">The document.</param>
    /// <returns>The scenario.</returns>
    /// <exception cref="InvalidOperationException">The document is not a scenario.</exception>
    public static PhoneScenario Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        try
        {
            return JsonSerializer.Deserialize<PhoneScenario>(json, Options)
                ?? throw new InvalidOperationException("The scenario document was empty.");
        }
        catch (JsonException exception)
        {
            // The person reading this is editing a file by hand, so say where it went wrong.
            throw new InvalidOperationException(
                $"The scenario could not be read: {exception.Message}", exception);
        }
    }

    /// <summary>Reads a scenario from a file.</summary>
    /// <param name="path">Where the file is.</param>
    /// <returns>The scenario.</returns>
    public static PhoneScenario Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"No scenario file at '{path}'.", path);
        }

        return Parse(File.ReadAllText(path));
    }

    /// <summary>Writes a scenario as JSON.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <returns>The document.</returns>
    public static string Write(PhoneScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);

        return JsonSerializer.Serialize(scenario, Options);
    }

    /// <summary>Writes a scenario to a file.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="path">Where to write it.</param>
    public static void Save(PhoneScenario scenario, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        File.WriteAllText(path, Write(scenario));
    }
}
