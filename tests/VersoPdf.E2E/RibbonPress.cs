using Xunit;

namespace VersoPdf.E2E;

// F29: a command of the ribbon as a user gives it, once its button can be pressed: the ribbon dims a document's commands until the page
// has said what it shows, a few tens of milliseconds after it is ready. A command never available fails after 10 s.
internal static class Ribbon
{
    public static async Task PressAsync(AppHost app, string id)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                await app.CommandAsync("ribbon", new { id });
                return;
            }
            catch (Exception e) when (e.Message.Contains("no such enabled ribbon command", StringComparison.Ordinal) && sw.Elapsed < TimeSpan.FromSeconds(10))
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
        }
    }
}
