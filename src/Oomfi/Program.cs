namespace Oomfi;

public static class Program
{
    public static void Main(string[] args)
    {
        AppKit.Launch((OomfiApp)new() { Title = "Oomfi" });
    }
}
