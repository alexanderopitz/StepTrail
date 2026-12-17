// WPF-Projekte nehmen System.IO nicht in die impliziten usings auf
// (Namenskonflikt Path mit System.Windows.Shapes.Path). Wir nutzen Shapes nicht im C#-Code.
global using System.IO;
