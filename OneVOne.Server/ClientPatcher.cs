using Mono.Cecil;
using Mono.Cecil.Cil;
using OneVOne.Photon;

namespace OneVOne;

/// <summary>Points the game at this server. Originals are kept next to the changed files as *.orig, and unpatch puts them back.</summary>
static class ClientPatcher
{
    const string ApiUrl = "https://us-central1-justbuild-cdb86.cloudfunctions.net/";
    const string PhotonHost = "ns.photonengine.io";

    // Photon's settings asset: version "0.306", UseNameServer = 1, four empty fields, the protocol (0 = UDP, 1 = TCP), EnableProtocolFallback = 1.
    static readonly byte[] PhotonSettings = [5, 0, 0, 0, .. "0.306"u8, 0, 0, 0, 1, 0, 0, 0, .. new byte[16], 0, 0, 0, 0, 1, 0, 0, 0];

    public static int Run(string[] args)
    {
        if (args.Length is < 2 or > 3 || args[0] is not ("patch" or "unpatch"))
        {
            Console.Error.WriteLine("""
                Usage:
                  dotnet run -- patch "<game folder>" [server host or IP, default 127.0.0.1]
                  dotnet run -- unpatch "<game folder>"
                """);
            return 2;
        }
        var data = Path.Combine(args[1], "1v1_LOL_Data");
        string game = Path.Combine(data, "Managed", "1v1.dll"), photon = Path.Combine(data, "Managed", "PhotonRealtime.dll"), chat = Path.Combine(data, "Managed", "PhotonChat.dll"), assets = Path.Combine(data, "resources.assets");
        string[] files = [game, photon, chat, assets];
        try
        {
            if (files.FirstOrDefault(f => !File.Exists(f)) is { } missing) throw new InvalidDataException($"{missing} isn't there. Is that the 1v1.LOL folder?");
            if (args[0] == "unpatch")
            {
                foreach (var file in files.Where(f => File.Exists(f + ".orig"))) File.Move(file + ".orig", file, overwrite: true);
                Console.WriteLine("Original files are back.");
                return 0;
            }
            var host = args.ElementAtOrDefault(2) ?? "127.0.0.1";
            if (Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4)) throw new InvalidDataException($"'{host}' isn't a host name or IPv4 address");

            // Build every new file before touching the game, so an unknown game version changes nothing.
            byte[][] patched = [ReplaceString(game, ApiUrl, $"http://{host}:{GameApi.Port}/"), ReplaceString(photon, PhotonHost, host), ReplaceString(chat, PhotonHost, host, UseChatPort), UseTcp(assets)];
            for (var i = 0; i < files.Length; i++)
            {
                if (!File.Exists(files[i] + ".orig")) File.Copy(files[i], files[i] + ".orig");
                File.WriteAllBytes(files[i], patched[i]);
            }
            Console.WriteLine($"Patched. The game now talks to {host}.");
            return 0;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Nothing worked out: {e.Message}");
            return 1;
        }
    }

    static byte[] Original(string file) => File.ReadAllBytes(File.Exists(file + ".orig") ? file + ".orig" : file);

    static byte[] ReplaceString(string file, string from, string to, Action<ModuleDefinition>? more = null)
    {
        using var resolver = new DefaultAssemblyResolver();
        resolver.AddSearchDirectory(Path.GetDirectoryName(file));
        using var module = ModuleDefinition.ReadModule(new MemoryStream(Original(file)), new ReaderParameters { AssemblyResolver = resolver });
        var hits = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).SelectMany(m => m.Body.Instructions)
            .Where(i => i.OpCode == OpCodes.Ldstr && (string)i.Operand == from).ToList();
        if (hits.Count == 0) throw new InvalidDataException($"{Path.GetFileName(file)} doesn't mention {from}, so this is a game version I don't know");
        foreach (var instruction in hits) instruction.Operand = to;
        more?.Invoke(module);
        using var output = new MemoryStream();
        module.Write(output);
        return output.ToArray();
    }

    /// <summary>Photon's chat has its own name server on the same port as the game's one, so it moves to a free port, over TCP.</summary>
    static void UseChatPort(ModuleDefinition module)
    {
        var methods = module.GetTypes().SelectMany(t => t.Methods).Where(m => m.HasBody).ToList();
        var ports = methods.SelectMany(m => m.Body.Instructions).Where(i => i.OpCode == OpCodes.Ldc_I4 && (int)i.Operand == PhotonServer.NamePort).ToList();
        var connect = methods.SingleOrDefault(m => m is { Name: "ConnectUsingSettings", DeclaringType.Name: "ChatClient" });
        var protocol = connect?.Body.Instructions.SingleOrDefault(i => i.OpCode == OpCodes.Ldfld && ((FieldReference)i.Operand).Name == "Protocol");
        if (ports.Count != 1 || protocol == null) throw new InvalidDataException("PhotonChat.dll isn't the version I know");
        ports[0].Operand = PhotonServer.ChatPort;
        connect!.Body.GetILProcessor().InsertBefore(protocol, Instruction.Create(OpCodes.Pop));
        (protocol.OpCode, protocol.Operand) = (OpCodes.Ldc_I4_1, null);
    }

    static byte[] UseTcp(string file)
    {
        var data = Original(file);
        var at = data.AsSpan().IndexOf(PhotonSettings);
        if (at < 0) throw new InvalidDataException("couldn't find the Photon settings in resources.assets");
        data[at + PhotonSettings.Length - 8] = 1;
        return data;
    }
}
