using FreeGameLauncher.Core;

// Commands are added phase by phase (plan section 12): doctor, scan steam, accounts, switch, play, sync, list.
switch (args.FirstOrDefault())
{
    case "doctor":
        Console.WriteLine($"Data folder: {AppPaths.DataDir}");
        Console.WriteLine($".NET: {Environment.Version}");
        return 0;
    default:
        Console.WriteLine("Usage: fgl <command>");
        Console.WriteLine("  doctor   show environment info");
        return args.Length == 0 ? 0 : 1;
}
