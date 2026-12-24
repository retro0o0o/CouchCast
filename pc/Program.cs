namespace CouchCast;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\CouchCast", out bool first);
        if (!first) { MessageBox.Show("CouchCast is already open.", "CouchCast"); return; }
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(args.FirstOrDefault(File.Exists)));
    }
}
