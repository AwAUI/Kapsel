using System.Text.Json.Serialization;
using Kapsel.Core;

internal record CliMessage(string? Path = null, string? Output = null, string? Yaml = null, string? Error = null);

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(CliMessage))]
[JsonSerializable(typeof(PlanItem[]))]
[JsonSerializable(typeof(List<Outcome>))]
[JsonSerializable(typeof(RemoteStatus))]
[JsonSerializable(typeof(EnvironmentReport))]
[JsonSerializable(typeof(SigningCertificate[]))]
[JsonSerializable(typeof(SigningCheck[]))]
[JsonSerializable(typeof(UpdateResult))]
[JsonSerializable(typeof(FormatInfo[]))]
internal partial class CliJson : JsonSerializerContext;
