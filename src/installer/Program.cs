using ManagedUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SbinInstaller.Models;
using SbinInstaller.Services;
using System.CommandLine;
using System.CommandLine.Binding;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SbinInstaller;

/// <summary>
/// Main program entry point with command-line argument parsing
/// Mimics macOS /usr/sbin/installer command structure and behavior
/// </summary>
class Program
{
    [SupportedOSPlatform("windows")]
    static async Task<int> Main(string[] args)
    {
        // The file log is the durable record of every install; the console stays
        // the interactive surface and is unchanged by it.
        var fileLog = FileLog.ForTool("sbin-installer");
        MsiInstaller.PruneVerboseLogs(fileLog, TimeSpan.FromDays(30));

        // Set up dependency injection with minimal logging initially
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddConsole().SetMinimumLevel(LogLevel.Warning));
        services.AddSingleton(fileLog);
        services.AddSingleton<PackageInstaller>();

        var serviceProvider = services.BuildServiceProvider();
        var logger = serviceProvider.GetRequiredService<ILogger<Program>>();
        var installer = serviceProvider.GetRequiredService<PackageInstaller>();

        // Create command-line interface
        var rootCommand = new RootCommand("A lightweight package installer for Windows supporting .pkg and .nupkg formats")
        {
            Name = "installer"
        };

        // Add positional argument for package path (like macOS installer)
        var packageArgument = new Argument<string?>(
            name: "package",
            description: "Path to the .pkg or .nupkg file to install")
        {
            Arity = ArgumentArity.ZeroOrOne
        };

        // Core installation options
        // TODO(pkg-sunset): Remove .pkg option handling
        var pkgOption = new Option<string>(
            aliases: new[] { "--pkg", "-pkg" },
            description: "Path to the .pkg or .nupkg file to install")
        {
            IsRequired = false
        };

        var targetOption = new Option<string>(
            aliases: new[] { "--target", "-target" },
            description: "Target directory or device for installation",
            getDefaultValue: () => "\\");

        // Information options
        var pkgInfoOption = new Option<bool>(
            aliases: new[] { "--pkginfo", "-pkginfo" },
            description: "Display package information");

        var domInfoOption = new Option<bool>(
            aliases: new[] { "--dominfo", "-dominfo" },
            description: "Display domains that can be installed into");

        var volInfoOption = new Option<bool>(
            aliases: new[] { "--volinfo", "-volinfo" },
            description: "Display volumes that can be installed onto");

        var queryOption = new Option<string?>(
            aliases: new[] { "--query", "-query" },
            description: "Query package metadata flag (e.g., RestartAction)");

        // Output format options
        var verboseOption = new Option<bool>(
            aliases: new[] { "--verbose", "-verbose" },
            description: "Display detailed information");

        var verboseROption = new Option<bool>(
            aliases: new[] { "--verboseR", "-verboseR" },
            description: "Display detailed information with simplified progress output");

        var dumpLogOption = new Option<bool>(
            aliases: new[] { "--dumplog", "-dumplog" },
            description: "Write log information to standard error");

        var plistOption = new Option<bool>(
            aliases: new[] { "--plist", "-plist" },
            description: "Display information in XML plist format");

        // Security options
        var allowUntrustedOption = new Option<bool>(
            aliases: new[] { "--allowUntrusted", "-allowUntrusted" },
            description: "Accepted for compatibility; no effect (package signatures are not verified)");

        // Version and help
        var versionOption = new Option<bool>(
            aliases: new[] { "--vers", "-vers" },
            description: "Display version information");

        var configOption = new Option<bool>(
            aliases: new[] { "--config", "-config" },
            description: "Display command line parameters");

        // Path options
        var tempDirOption = new Option<string?>(
            aliases: new[] { "--temp-dir", "-tempdir" },
            description: "Custom temporary directory for package extraction (use a shorter path like C:\\PkgTemp to avoid MAX_PATH issues)");

        // Add positional argument first
        rootCommand.AddArgument(packageArgument);

        // Add all options to root command
        rootCommand.AddOption(pkgOption);
        rootCommand.AddOption(targetOption);
        rootCommand.AddOption(pkgInfoOption);
        rootCommand.AddOption(domInfoOption);
        rootCommand.AddOption(volInfoOption);
        rootCommand.AddOption(queryOption);
        rootCommand.AddOption(verboseOption);
        rootCommand.AddOption(verboseROption);
        rootCommand.AddOption(dumpLogOption);
        rootCommand.AddOption(plistOption);
        rootCommand.AddOption(allowUntrustedOption);
        rootCommand.AddOption(versionOption);
        rootCommand.AddOption(configOption);
        rootCommand.AddOption(tempDirOption);

        // Set up command handler
        rootCommand.SetHandler(async (options) =>
        {
            try
            {
                await HandleCommandAsync(options, logger, installer);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Unhandled exception occurred");
                fileLog.Error("Unhandled exception", ex);
                Environment.Exit(1);
            }
        },
        new InstallOptionsBinder(
            packageArgument, pkgOption, targetOption, pkgInfoOption, domInfoOption, volInfoOption,
            queryOption, verboseOption, verboseROption, dumpLogOption, plistOption,
            allowUntrustedOption, versionOption, configOption, tempDirOption));

        return await rootCommand.InvokeAsync(args);
    }

    [SupportedOSPlatform("windows")]
    static async Task HandleCommandAsync(InstallOptions options, ILogger<Program> logger, PackageInstaller installer)
    {
        // Handle version display
        if (options.ShowVersion)
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            var buildDate = GetBuildTimestamp();
            Console.WriteLine($"installer version {buildDate}");
            return;
        }

        // Handle config display
        if (options.ShowConfig)
        {
            var config = SerializeConfigForDisplay(options);
            Console.WriteLine(config);
            return;
        }

        // Handle domain info
        if (options.ShowDomInfo)
        {
            ShowDomainInfo(options.PlistFormat);
            return;
        }

        // Handle volume info
        if (options.ShowVolInfo)
        {
            ShowVolumeInfo(options.PlistFormat);
            return;
        }

        // Require package path for other operations
        if (string.IsNullOrEmpty(options.PackagePath))
        {
            logger.LogError("Package path is required. Use --pkg <pathToPackage>");
            Environment.Exit(1);
        }

        // Set logging level based on verbosity
        if (options.Verbose || options.VerboseR || options.DumpLog)
        {
            Console.WriteLine("Verbose logging enabled");
        }

        // Handle package info display
        if (options.ShowPkgInfo)
        {
            await ShowPackageInfoAsync(options, installer, logger);
            return;
        }

        // Handle query operations
        if (!string.IsNullOrEmpty(options.QueryFlag))
        {
            await HandleQueryAsync(options, installer, logger);
            return;
        }

        // Default: Install the package
        Console.WriteLine($"Installing package: {Path.GetFileName(options.PackagePath)}");
        
        var result = await installer.InstallAsync(options);
        
        // Display logs if verbose or dumplog is enabled
        if (options.Verbose || options.VerboseR || options.DumpLog)
        {
            foreach (var log in result.Logs)
            {
                Console.WriteLine(log);
            }
        }
        else
        {
            // Show key progress information in non-verbose mode
            foreach (var log in result.Logs)
            {
                // Show important progress messages
                if (log.StartsWith("Package:") || 
                    log.StartsWith("Script:") ||
                    log.StartsWith("Files:") ||
                    (log.StartsWith("Mode:") && log.Contains("Copy-type")) ||
                    log.Contains("completed successfully") ||
                    log.Contains("failed"))
                {
                    Console.WriteLine(log);
                }
            }
        }

        if (result.Success)
        {
            Console.WriteLine("Installation completed successfully");
            if (!string.IsNullOrEmpty(result.RestartAction) && result.RestartAction != "None")
            {
                Console.WriteLine($"Restart required: {result.RestartAction}");
            }
        }
        else
        {
            Console.WriteLine($"Installation failed: {result.Message}");
            Environment.Exit(result.ExitCode);
        }
    }
    
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Configuration display is for debugging, trimming compatibility not critical")]
    private static string SerializeConfigForDisplay(InstallOptions options)
    {
        return JsonSerializer.Serialize(options, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string GetBuildTimestamp()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        if (version != null && version.Major > 2000)
        {
            // If version is in timestamp format (YYYY.MM.DD.HHMM), use it directly
            return $"{version.Major}.{version.Minor:D2}.{version.Build:D2}.{version.Revision:D4}";
        }
        else
        {
            // Fallback to current timestamp format
            var now = DateTime.Now;
            return $"{now.Year}.{now.Month:D2}.{now.Day:D2}.{now.Hour:D2}{now.Minute:D2}";
        }
    }

    static void ShowDomainInfo(bool plistFormat)
    {
        var domains = new[] { "LocalSystem", "CurrentUserHomeDirectory", "AdminTools" };
        
        if (plistFormat)
        {
            Console.WriteLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            Console.WriteLine("<plist version=\"1.0\">");
            Console.WriteLine("<array>");
            foreach (var domain in domains)
            {
                Console.WriteLine($"    <string>{domain}</string>");
            }
            Console.WriteLine("</array>");
            Console.WriteLine("</plist>");
        }
        else
        {
            Console.WriteLine("Domains available for installation:");
            foreach (var domain in domains)
            {
                Console.WriteLine($"  {domain}");
            }
        }
    }

    static void ShowVolumeInfo(bool plistFormat)
    {
        var drives = DriveInfo.GetDrives().Where(d => d.IsReady);
        
        if (plistFormat)
        {
            Console.WriteLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            Console.WriteLine("<plist version=\"1.0\">");
            Console.WriteLine("<array>");
            foreach (var drive in drives)
            {
                Console.WriteLine($"    <string>{drive.Name}</string>");
            }
            Console.WriteLine("</array>");
            Console.WriteLine("</plist>");
        }
        else
        {
            Console.WriteLine("Volumes available for installation:");
            foreach (var drive in drives)
            {
                var freeSpace = drive.AvailableFreeSpace / (1024 * 1024 * 1024);
                var totalSize = drive.TotalSize / (1024 * 1024 * 1024);
                Console.WriteLine($"  {drive.Name} - {freeSpace:F1}GB free of {totalSize:F1}GB ({drive.DriveFormat})");
            }
        }
    }

    static bool IsMsi(string packagePath) =>
        Path.GetExtension(packagePath).Equals(".msi", StringComparison.OrdinalIgnoreCase);

    static void ShowMsiInfo(MsiInfo msi, bool plistFormat)
    {
        if (plistFormat)
        {
            static string Entry(string key, string value) =>
                $"    <key>{key}</key><string>{SecurityElement.Escape(value)}</string>";

            Console.WriteLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            Console.WriteLine("<plist version=\"1.0\">");
            Console.WriteLine("<dict>");
            Console.WriteLine(Entry("Name", msi.Name));
            Console.WriteLine(Entry("Version", msi.Version));
            Console.WriteLine(Entry("Description", msi.Description));
            Console.WriteLine(Entry("PackageType", nameof(PackageType.Msi)));
            Console.WriteLine(Entry("Authors", msi.Manufacturer));
            Console.WriteLine(Entry("Id", msi.ProductCode));
            Console.WriteLine("</dict>");
            Console.WriteLine("</plist>");
        }
        else
        {
            Console.WriteLine($"Package Type: {PackageType.Msi}");
            Console.WriteLine($"Package: {msi.Name}");
            Console.WriteLine($"Version: {msi.Version}");
            Console.WriteLine($"Description: {msi.Description}");
            Console.WriteLine($"Author: {msi.Manufacturer}");
            Console.WriteLine($"Product Code: {msi.ProductCode}");
            Console.WriteLine($"Upgrade Code: {msi.UpgradeCode}");
        }
    }

    // An MSI declares no restart action or license up front, so those read as for a .nupkg.
    static string QueryMsi(MsiInfo msi, string? flag) => flag?.ToLower() switch
    {
        "restartaction" => "None",
        "name" => msi.Name,
        "version" => msi.Version,
        "description" => msi.Description,
        "author" => msi.Manufacturer,
        "license" => string.Empty,
        "id" => msi.ProductCode,
        "packagetype" => nameof(PackageType.Msi),
        _ => $"Unknown query flag: {flag}"
    };

    static async Task ShowPackageInfoAsync(InstallOptions options, PackageInstaller installer, ILogger<Program> logger)
    {
        try
        {
            if (IsMsi(options.PackagePath))
            {
                ShowMsiInfo(MsiInstaller.ReadInfo(options.PackagePath), options.PlistFormat);
                return;
            }

            var packageInfo = await installer.GetPackageInfoAsync(options.PackagePath);
            
            if (options.PlistFormat)
            {
                // Simple XML representation
                Console.WriteLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
                Console.WriteLine("<plist version=\"1.0\">");
                Console.WriteLine("<dict>");
                Console.WriteLine($"    <key>Name</key><string>{packageInfo.GetPackageName()}</string>");
                Console.WriteLine($"    <key>Version</key><string>{packageInfo.GetPackageVersion()}</string>");
                Console.WriteLine($"    <key>Description</key><string>{packageInfo.GetPackageDescription()}</string>");
                Console.WriteLine($"    <key>PackageType</key><string>{packageInfo.PackageType}</string>");
                
                if (packageInfo.PackageType == PackageType.Pkg)
                {
                    Console.WriteLine($"    <key>RestartAction</key><string>{packageInfo.BuildInfo.RestartAction}</string>");
                }
                else if (packageInfo.NuspecInfo != null)
                {
                    Console.WriteLine($"    <key>Authors</key><string>{packageInfo.NuspecInfo.Metadata.Authors}</string>");
                    Console.WriteLine($"    <key>Id</key><string>{packageInfo.NuspecInfo.Metadata.Id}</string>");
                }
                
                Console.WriteLine("</dict>");
                Console.WriteLine("</plist>");
            }
            else
            {
                Console.WriteLine($"Package Type: {packageInfo.PackageType}");
                Console.WriteLine($"Package: {packageInfo.GetPackageName()}");
                Console.WriteLine($"Version: {packageInfo.GetPackageVersion()}");
                Console.WriteLine($"Description: {packageInfo.GetPackageDescription()}");
                
                if (packageInfo.PackageType == PackageType.Nupkg && packageInfo.NuspecInfo != null)
                {
                    var nuspec = packageInfo.NuspecInfo.Metadata;
                    Console.WriteLine($"Id: {nuspec.Id}");
                    Console.WriteLine($"Authors: {nuspec.Authors}");
                    Console.WriteLine($"Owners: {nuspec.Owners}");
                    Console.WriteLine($"Project URL: {nuspec.ProjectUrl}");
                    Console.WriteLine($"License: {nuspec.License?.Value ?? nuspec.LicenseUrl}");
                    Console.WriteLine($"Tags: {nuspec.Tags}");
                    Console.WriteLine($"Copyright: {nuspec.Copyright}");
                    Console.WriteLine($"Dependencies: {nuspec.Dependencies.Count}");
                }
                // TODO(pkg-sunset): Remove PackageType.Pkg build-info display
                else if (packageInfo.PackageType == PackageType.Pkg)
                {
                    // Show BuildInfo details for .pkg files only
                    Console.WriteLine($"Author: {packageInfo.BuildInfo.Author}");
                    Console.WriteLine($"Install Location: {packageInfo.BuildInfo.InstallLocation}");
                    Console.WriteLine($"Target: {packageInfo.BuildInfo.Target}");
                    Console.WriteLine($"Restart Action: {packageInfo.BuildInfo.RestartAction}");
                }
                
                Console.WriteLine($"Payload Files: {packageInfo.PayloadFiles.Count}");
                Console.WriteLine($"Has Pre-install Script: {packageInfo.HasPreInstallScript}");
                Console.WriteLine($"Has Post-install Script: {packageInfo.HasPostInstallScript}");
                Console.WriteLine($"Has Chocolatey Scripts: {packageInfo.HasChocolateyBeforeModify || packageInfo.HasChocolateyBeforeInstall || packageInfo.HasChocolateyInstall}");
            }
            
            // Clean up temp directory
            if (Directory.Exists(packageInfo.ExtractedPath))
            {
                try { Directory.Delete(packageInfo.ExtractedPath, true); } catch { }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to read package information");
            Environment.Exit(1);
        }
    }

    static async Task HandleQueryAsync(InstallOptions options, PackageInstaller installer, ILogger<Program> logger)
    {
        try
        {
            if (IsMsi(options.PackagePath))
            {
                Console.WriteLine(QueryMsi(MsiInstaller.ReadInfo(options.PackagePath), options.QueryFlag));
                return;
            }

            var packageInfo = await installer.GetPackageInfoAsync(options.PackagePath);
            
            var result = options.QueryFlag?.ToLower() switch
            {
                "restartaction" => packageInfo.PackageType == PackageType.Pkg ? packageInfo.BuildInfo.RestartAction : "None",
                "name" => packageInfo.GetPackageName(),
                "version" => packageInfo.GetPackageVersion(),
                "description" => packageInfo.GetPackageDescription(),
                "author" => packageInfo.PackageType == PackageType.Nupkg && packageInfo.NuspecInfo != null 
                    ? packageInfo.NuspecInfo.Metadata.Authors 
                    : packageInfo.BuildInfo.Author,
                "license" => packageInfo.PackageType == PackageType.Nupkg && packageInfo.NuspecInfo != null
                    ? (packageInfo.NuspecInfo.Metadata.License?.Value ?? packageInfo.NuspecInfo.Metadata.LicenseUrl)
                    : packageInfo.BuildInfo.License,
                "id" => packageInfo.PackageType == PackageType.Nupkg && packageInfo.NuspecInfo != null
                    ? packageInfo.NuspecInfo.Metadata.Id
                    : packageInfo.BuildInfo.Name,
                "packagetype" => packageInfo.PackageType.ToString(),
                _ => $"Unknown query flag: {options.QueryFlag}"
            };
            
            Console.WriteLine(result);
            
            // Clean up temp directory
            if (Directory.Exists(packageInfo.ExtractedPath))
            {
                try { Directory.Delete(packageInfo.ExtractedPath, true); } catch { }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Query failed");
            Environment.Exit(1);
        }
    }
}

/// <summary>
/// Custom binder for InstallOptions to handle System.CommandLine binding
/// </summary>
public class InstallOptionsBinder : BinderBase<InstallOptions>
{
    private readonly Argument<string?> _packageArgument;
    private readonly Option<string> _pkgOption;
    private readonly Option<string> _targetOption;
    private readonly Option<bool> _pkgInfoOption;
    private readonly Option<bool> _domInfoOption;
    private readonly Option<bool> _volInfoOption;
    private readonly Option<string?> _queryOption;
    private readonly Option<bool> _verboseOption;
    private readonly Option<bool> _verboseROption;
    private readonly Option<bool> _dumpLogOption;
    private readonly Option<bool> _plistOption;
    private readonly Option<bool> _allowUntrustedOption;
    private readonly Option<bool> _versionOption;
    private readonly Option<bool> _configOption;
    private readonly Option<string?> _tempDirOption;

    public InstallOptionsBinder(
        Argument<string?> packageArgument, Option<string> pkgOption, Option<string> targetOption, Option<bool> pkgInfoOption,
        Option<bool> domInfoOption, Option<bool> volInfoOption, Option<string?> queryOption,
        Option<bool> verboseOption, Option<bool> verboseROption, Option<bool> dumpLogOption,
        Option<bool> plistOption, Option<bool> allowUntrustedOption, Option<bool> versionOption,
        Option<bool> configOption, Option<string?> tempDirOption)
    {
        _packageArgument = packageArgument;
        _pkgOption = pkgOption;
        _targetOption = targetOption;
        _pkgInfoOption = pkgInfoOption;
        _domInfoOption = domInfoOption;
        _volInfoOption = volInfoOption;
        _queryOption = queryOption;
        _verboseOption = verboseOption;
        _verboseROption = verboseROption;
        _dumpLogOption = dumpLogOption;
        _plistOption = plistOption;
        _allowUntrustedOption = allowUntrustedOption;
        _versionOption = versionOption;
        _configOption = configOption;
        _tempDirOption = tempDirOption;
    }

    protected override InstallOptions GetBoundValue(BindingContext bindingContext)
    {
        // Try positional argument first, then fall back to --pkg option
        var packagePath = bindingContext.ParseResult.GetValueForArgument(_packageArgument) 
                         ?? bindingContext.ParseResult.GetValueForOption(_pkgOption) 
                         ?? string.Empty;

        return new InstallOptions
        {
            PackagePath = packagePath,
            Target = bindingContext.ParseResult.GetValueForOption(_targetOption) ?? "\\",
            ShowPkgInfo = bindingContext.ParseResult.GetValueForOption(_pkgInfoOption),
            ShowDomInfo = bindingContext.ParseResult.GetValueForOption(_domInfoOption),
            ShowVolInfo = bindingContext.ParseResult.GetValueForOption(_volInfoOption),
            QueryFlag = bindingContext.ParseResult.GetValueForOption(_queryOption),
            Verbose = bindingContext.ParseResult.GetValueForOption(_verboseOption),
            VerboseR = bindingContext.ParseResult.GetValueForOption(_verboseROption),
            DumpLog = bindingContext.ParseResult.GetValueForOption(_dumpLogOption),
            PlistFormat = bindingContext.ParseResult.GetValueForOption(_plistOption),
            AllowUntrusted = bindingContext.ParseResult.GetValueForOption(_allowUntrustedOption),
            ShowVersion = bindingContext.ParseResult.GetValueForOption(_versionOption),
            ShowConfig = bindingContext.ParseResult.GetValueForOption(_configOption),
            TempDir = bindingContext.ParseResult.GetValueForOption(_tempDirOption)
        };
    }
}