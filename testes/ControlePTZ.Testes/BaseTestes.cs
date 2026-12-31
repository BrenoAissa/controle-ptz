using Xunit;
// Cada classe roda ao mesmo tempo que as outras; dentro da classe, um teste por vez.
[assembly: CollectionBehavior(MaxParallelThreads = 6)]
