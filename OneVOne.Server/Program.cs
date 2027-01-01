using OneVOne;

if (args.FirstOrDefault() is "patch" or "unpatch") return ClientPatcher.Run(args);

Server.Build(args).Run();
return 0;
