namespace Duo;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--apply-update", var update]) return LauncherUpdate.Apply(update);
            if (args is ["--resume-update", var token, "--test", ..])
            {
                if (!LauncherUpdate.Resume(token)) return 1;
                args = args[2..];
            }
            if (args is ["--test", var name, var directory, var operation] &&
                name.StartsWith("VM-RU Duo QA ", StringComparison.Ordinal) && !name.Contains('/') &&
                operation is "install" or "launch" or "offline" or "public" or "upgrade" or "cold")
            {
                Storage.Relative(name);
                var test = new TestOptions(name, operation is "public" or "upgrade" ? null : Path.GetFullPath(directory),
                    operation is "install" or "public" or "upgrade" or "cold",
                    operation == "offline", operation == "upgrade", operation == "cold");
                Play.RunAsync(status => Diagnostics.Write(status.ToString()), test, CancellationToken.None)
                    .GetAwaiter().GetResult();
                return 0;
            }

            var resume = args is ["--resume-update", _];
            var updated = args is ["--updated", _];
            var previous = args is ["--previous"];
            var developer = args is ["--developer"];
            if (!resume && !updated && !previous && !developer && args.Length != 0) return 2;
            if (!resume && !updated && !previous && LauncherUpdate.Redirect(args)) return 0;
            ApplicationConfiguration.Initialize();
            using var form = new LauncherForm(resume, previous, developer);
            if (resume && !LauncherUpdate.Resume(args[1])) return 1;
            if (updated) form.Shown += (_, _) => LauncherUpdate.MarkShown(args[1]);
            Application.Run(form);
            return 0;
        }
        catch (Exception ex)
        {
            Diagnostics.Error(ex.ToString());
            if (args.Length == 0) MessageBox.Show(ex.Message, "VM-RU Duo",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
