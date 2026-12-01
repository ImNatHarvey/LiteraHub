using Xunit;

// Avoid concurrent SQL Express database bootstrap across test collections.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
