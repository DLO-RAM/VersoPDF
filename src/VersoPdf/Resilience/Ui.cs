namespace VersoPdf.Resilience;

// The single entry point for fire-and-forget UI work: exceptions are caught, logged and reported, never lost.
public static class Ui
{
    // Shows the error to the user (set by the window); null: log only.
    public static Action<Exception>? Report { get; set; }

    public static async void Run(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            await work().ConfigureAwait(true);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error("ui task", e);
            try
            {
                Report?.Invoke(e);
            }
            catch (Exception again) when (again is not OutOfMemoryException)
            {
                Log.Error("ui report", again);
            }
        }
    }
}
