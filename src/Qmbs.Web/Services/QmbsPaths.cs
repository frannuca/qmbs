namespace Qmbs.Web.Services;

/// <summary>Where the example requests and the loan database live.</summary>
public sealed record QmbsPaths(string Examples, string Database)
{
    /// <summary>
    /// Configuration (<c>Qmbs:Examples</c>, <c>Qmbs:Database</c>) wins; otherwise the repository root is found by
    /// walking up from the content root to the folder holding <c>Qmbs.slnx</c>, and the database defaults to
    /// <c>$QMBS_DB</c>, then <c>data/qmbs.db</c> under the root, as in the CLI.
    /// </summary>
    public static QmbsPaths Resolve(IConfiguration config, string contentRoot)
    {
        string root = FindRoot(contentRoot) ?? contentRoot;
        string examples = config["Qmbs:Examples"] is { Length: > 0 } e ? e : Path.Combine(root, "examples");
        string database = config["Qmbs:Database"] is { Length: > 0 } d ? d
            : Environment.GetEnvironmentVariable("QMBS_DB") is { Length: > 0 } env ? env
            : Path.Combine(root, "data", "qmbs.db");
        return new QmbsPaths(Path.GetFullPath(examples), Path.GetFullPath(database));
    }

    internal static string? FindRoot(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Qmbs.slnx"))) return dir.FullName;
        return null;
    }
}
