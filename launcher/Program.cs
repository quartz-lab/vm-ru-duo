namespace Duo;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--resume-update", var token, "--test", ..])
            {
                if (!LauncherUpdate.Resume(token)) return 1;
                args = args[2..];
            }
            if (args is ["--test", var name, var directory, var operation] &&
                name.StartsWith("VM-RU Duo QA ", StringComparison.Ordinal) && !name.Contains('/') &&
                operation is "install" or "launch" or "offline" or "public" or "upgrade")
            {
                Storage.Relative(name);
                var test = new TestOptions(name, operation is "public" or "upgrade" ? null : Path.GetFullPath(directory),
                    operation is "install" or "public" or "upgrade",
                    operation == "offline", operation == "upgrade");
                Play.RunAsync((message, _) => Diagnostics.Write(message), test, CancellationToken.None)
                    .GetAwaiter().GetResult();
                return 0;
            }

            var resume = args is ["--resume-update", _];
            if (!resume && args.Length != 0) return 2;
            if (!resume && LauncherUpdate.Redirect()) return 0;
            ApplicationConfiguration.Initialize();
            using var form = new LauncherForm(resume);
            if (resume && !LauncherUpdate.Resume(args[1])) return 1;
            Application.Run(form);
            return 0;
        }
        catch (Exception ex)
        {
            Diagnostics.Write(ex.ToString());
            if (args.Length == 0) MessageBox.Show(ex.Message, "VM-RU Duo",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
