using Nexa.Native.Minecraft.Services;
using Nexa.Native.Services.Wire;
using Nexa.Services.Minecraft.Install;

namespace Nexa.Native.Minecraft;

internal sealed partial class MinecraftServiceSession
{
    private async Task<ModpackFileDecision> AskAboutMissingFilesAsync(MinecraftModpackIssues missing, CancellationToken token)
    {
        using var request = MinecraftServiceProtocol.Request(MinecraftHostOperations.ModpackFileDecision);
        request.MinecraftModpackIssues(missing);
        byte[] bytes = await _endpoint.InvokeAsync(request.Finish(), token).ConfigureAwait(false);
        using var reader = new ServiceWireReader(bytes);
        var answer = (ModpackFileDecision)reader.Int32();
        reader.End();
        if (!Enum.IsDefined(answer)) throw new InvalidDataException("Invalid modpack file decision.");
        return answer;
    }
}
