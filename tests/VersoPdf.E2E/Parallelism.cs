using Xunit.Sdk;
using Xunit.v3;

// Every test launches its own app (own data root, instance scope, control pipe, CDP port), so tests run in parallel one by one,
// not class by class. 5 threads: measured on a 20-thread PC; more WebView2 instances at once expose timing races in some tests.
// DisableParallelization (run alone, after the parallel tests) marks: the production-mode tests (real instance names, pipe
// listing), the real keyboard/foreground tests, the OS clipboard, time measurements (E-PERF-02, the 200 ms rule of E-F20-11),
// and tests that race the app under load (fixed delays, a state read before an asynchronous write).
[assembly: Parallelization(Mode = ParallelMode.All, MaxThreads = 5)]
