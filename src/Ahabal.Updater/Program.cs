using Ahabal.Core.Updates;

// One job, and an exit code that says how it went: ElevatedUpdate.Describe has the words.
// Anything else it is started with is refused, so this executable cannot be borrowed to do
// some other thing as administrator.
return args.Length > 0 && args[0] == ElevatedUpdate.Flag
    ? ElevatedUpdate.Run(args)
    : 2;
