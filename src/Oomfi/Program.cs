namespace Oomfi;

public static class Program
{
    public static void Main(string[] args)
    {
        OomfiApp app = new() { AppTitle = "Oomfi" };
        app.Run(args);
    }
}
