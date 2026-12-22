global using System.IO;
global using System.Linq;
global using System.Collections.Generic;
global using System.Threading;
global using System.Threading.Tasks;
global using Path = System.IO.Path;
#if !MAC
// short names shared with the Mac version (there: Mac\Wpf\Names.cs)
global using WColor = System.Windows.Media.Color;
global using DropShadowEffect = System.Windows.Media.Effects.DropShadowEffect;
global using DrawnElement = System.Windows.FrameworkElement;
global using BitmapSource = System.Windows.Media.Imaging.BitmapSource;
#endif
