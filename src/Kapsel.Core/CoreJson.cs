using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kapsel.Core;

// Share the recipe's wire format with the CLI, even when reflection is trimmed.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Recipe))]
[JsonSerializable(typeof(PackageManifest))]
[JsonSerializable(typeof(GitHubActions.Run[]))]
internal partial class CoreJson : JsonSerializerContext
{
    internal static readonly CoreJson Wire = new(new JsonSerializerOptions(Kapsel.Core.Recipe.Json));
}
