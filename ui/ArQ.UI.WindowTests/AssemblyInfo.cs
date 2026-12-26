// One window test at a time, as the app has one window thread. Side by side they take the focus from each other, and
// a row was now and then laid out one pixel high.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
