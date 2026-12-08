using Gust.Release;

// new-key <path>
//   Makes a signing key, locked with a passphrase typed by hand. Prints the public half, which goes into UpdateKeys.cs.
// release --key <path> --notes <file> [--dry-run]
//   Builds both versions from origin/master on GitHub, signs them and publishes the release. Asks before it builds.
// rehearse <commit> --notes <file>
//   The same build, checks and packaging from a local commit, signed with a key made and thrown away. Publishes nothing.
// test-package <exe> <standard|ai> <version> <folder>
//   A package a Debug build can install, for trying updates on one PC.
return args switch
{
    ["new-key", var path] => KeyCommand.Run(path),
    ["release", "--key", var key, "--notes", var notes] => ReleaseCommand.Release(key, notes, dryRun: false),
    ["release", "--key", var key, "--notes", var notes, "--dry-run"] => ReleaseCommand.Release(key, notes, dryRun: true),
    ["rehearse", var commit, "--notes", var notes] => ReleaseCommand.Rehearse(commit, notes),
    ["test-package", var exe, var flavor, var version, var folder] => TestPackageCommand.Run(exe, flavor, version, folder),
    _ => Usage(),
};

static int Usage()
{
    Console.WriteLine("""
        usage:
          Gust.Release new-key <path>
          Gust.Release release --key <path> --notes <file> [--dry-run]
          Gust.Release rehearse <commit> --notes <file>
          Gust.Release test-package <exe> <standard|ai> <version> <folder>
        """);
    return 2;
}
