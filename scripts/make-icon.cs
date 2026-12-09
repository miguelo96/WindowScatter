// Writes Assets/WindowScatter.ico (the exe's icon) from AppIcon, the same
// drawing the tray uses. Run after changing AppIcon:  dotnet run --file scripts/make-icon.cs
#:project ../WindowScatter.csproj
#:property TargetFramework=net10.0-windows
#:property UseWindowsForms=true
#:property PublishAot=false

string path = args.Length > 0 ? args[0] : Path.Combine(Directory.GetCurrentDirectory(), "Assets", "WindowScatter.ico");
File.WriteAllBytes(path, WindowScatter.AppIcon.Ico);
Console.WriteLine($"Wrote {path}");
