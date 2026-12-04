// WPF loads the compiled XAML of a window through System.IO.Packaging, which is not safe against several windows being built at
// the same moment on different threads (it fails now and then with an ArgumentOutOfRangeException). The tests run one after the other.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
