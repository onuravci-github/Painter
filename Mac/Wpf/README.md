# Mac/Wpf: the names the Windows screens use, on Avalonia

Painter's screens, tools and panels are written once (`MainWindow.*.cs`, `Tools\`, `UI\`, `View\`). On Windows they are compiled
against WPF. On the Mac the same files are compiled against Avalonia, and this folder supplies what is named or behaves
differently: type names (`Names.cs`), properties such as `Visibility` and `ToolTip` (`Extensions.cs`), mouse and keyboard events
(`Input.cs`), drawing and bitmaps (`Media.cs`), small animations (`Animation.cs`) and a few controls (`Controls.cs`).

- It only covers what Painter uses. A new WPF call in a shared file shows up as a compile error of `Painter.Mac.csproj`: add it here,
  or put the two versions next to each other with `#if MAC`.
- ⌘ on the Mac is `ModifierKeys.Control` here, so shortcuts are written once. Control + click counts as a right click.
