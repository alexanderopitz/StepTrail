// WPF projects don't include System.IO in the implicit usings
// (name clash of Path with System.Windows.Shapes.Path). We don't use Shapes in C# code.
global using System.IO;
