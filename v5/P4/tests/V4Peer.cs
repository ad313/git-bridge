using System.Security.Cryptography;
using System.Text.Json;
using BridgeDesktop;

var root = args[0];
var role = args[1];
var action = args[2];
if (action == "cleanup")
{
    var state = Path.Combine(root, "settings.json");
    if (File.Exists(state))
    {
        var config = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(state))!;
        using var key = CngKey.Open("GitBridge.V4.P5." + config.Device.ToString("N"));
        key.Delete();
    }
    return;
}
using var session = new Session(root, role: role);
switch (action)
{
    case "accept":
        Console.WriteLine(session.Service.Accept(args[3]));
        break;
    case "send":
        var selection = new Dictionary<Guid,string[]>();
        if(args.Length>3) selection[session.Config.Projects[0].Id]=[args[3]];
        var draft=session.Service.Prepare(selection)!;
        Console.WriteLine(session.Service.Publish(draft,long.MaxValue,true,true));
        break;
    case "fingerprint":
        Console.WriteLine(session.Fingerprint);
        break;
    case "export":
        Console.WriteLine(session.ExportCard(args[3]));
        break;
    case "import":
        session.ImportCard(args[3], args[4]);
        Console.WriteLine(JsonSerializer.Serialize(session.Config.Projects));
        break;
    case "add":
        session.Add(args[3], args[4], args[5], args[6]);
        break;
    default:
        throw new ArgumentException("Unknown test action");
}

