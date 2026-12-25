using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Xunit;

namespace ZuvoSign.Tests;

internal static class Repo
{
    /// <summary>The package folder (the one with Directory.Build.props and CHANGELOG.md).</summary>
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            if (File.Exists(Path.Combine(d.FullName, "Directory.Build.props")) && File.Exists(Path.Combine(d.FullName, "CHANGELOG.md")))
            {
                return d.FullName;
            }
        }

        throw new InvalidOperationException("The package folder was not found above " + AppContext.BaseDirectory);
    }
}

public class GeneratedTests
{
    [Fact]
    public void Generated_files_are_fresh()
    {
        // The real generator, built before the tests (a project reference), in check mode: a changed API document fails here.
        var config = typeof(GeneratedTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug";
        var dll = Path.Combine(Repo.Root, "tools", "ZuvoSign.Generator", "bin", config, "net10.0", "ZuvoSign.Generator.dll");
        Assert.True(File.Exists(dll), "The generator was not built: " + dll);
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrEmpty(dotnet) || !File.Exists(dotnet))
        {
            var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            dotnet = !string.IsNullOrEmpty(root) && File.Exists(Path.Combine(root, "dotnet")) ? Path.Combine(root, "dotnet") : "dotnet";
        }

        var psi = new ProcessStartInfo(dotnet) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add(dll);
        psi.ArgumentList.Add("--check");
        psi.ArgumentList.Add("--root");
        psi.ArgumentList.Add(Repo.Root);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, stdout + stderr);
        Assert.Contains("Generated files match the OpenAPI document.", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_operation_has_a_named_method()
    {
        Assert.Equal(53, Operations.All.Count);
        foreach (var op in Operations.All)
        {
            var type = op.ClientResource.Length == 0 ? typeof(ZuvoSignClient) : typeof(ZuvoSignClient).GetProperty(op.ClientResource)!.PropertyType;
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name == op.ClientMethod).ToList();
            Assert.True(methods.Count > 0, $"{op.Id}: no {type.Name}.{op.ClientMethod}");
            Assert.All(methods, m =>
            {
                var ps = m.GetParameters();
                Assert.Equal(typeof(System.Threading.CancellationToken), ps[^1].ParameterType);
                Assert.Equal(typeof(RequestOptions), ps[^2].ParameterType);
            });
        }
    }

    [Fact]
    public void Names_match_the_shared_table_in_dotnet_style()
    {
        string Pascal(string s) => string.Concat(s.Split('_').Select(x => char.ToUpperInvariant(x[0]) + x[1..]));
        foreach (var op in Operations.All)
        {
            Assert.Equal(Pascal(op.Name) + "Async", op.ClientMethod);
            Assert.Equal(op.Resource == "client" ? "" : Pascal(op.Resource), op.ClientResource);
        }

        Assert.Equal("CreateShareLinkAsync", Operations.PostTemplatesByIdShareLinks.ClientMethod);
        Assert.Equal("WebhookEndpoints", Operations.PostWebhookDeliveriesByIdResend.ClientResource);
    }

    [Fact]
    public void Operation_table_shape()
    {
        Assert.Equal("cursor", Operations.GetEnvelopes.CursorParam);
        Assert.Equal("next_after", Operations.GetEvents.NextField);
        Assert.True(Operations.PostEnvelopes.Multipart && Operations.PostVerify.Multipart);
        Assert.True(Operations.GetEnvelopesByIdDownload.Binary);
        Assert.All(Operations.All, op => Assert.StartsWith("/v1/", op.Path, StringComparison.Ordinal));
        Assert.Equal(Operations.ApiVersion, ZuvoSignClient.BuiltForApiVersion);
    }

    [Fact]
    public void Constants_from_the_document()
    {
        Assert.Contains("envelope.completed", WebhookEventTypes.All);
        Assert.Contains("resource_missing", ErrorCodes.All);
        Assert.Equal("idempotency_key_reused", ErrorCodes.IdempotencyKeyReused);
    }

    [Fact]
    public void Every_paged_list_has_an_all_method()
    {
        foreach (var op in Operations.All.Where(o => o.CursorParam is not null))
        {
            var type = typeof(ZuvoSignClient).GetProperty(op.ClientResource)!.PropertyType;
            var name = op.Name == "list" ? "ListAllAsync" : op.ClientMethod.Replace("Async", "AllAsync", StringComparison.Ordinal);
            Assert.NotNull(type.GetMethod(name));
        }
    }
}

public class VersionTests
{
    [Fact]
    public void Version_is_the_one_in_Directory_Build_props_and_the_changelog()
    {
        var props = File.ReadAllText(Path.Combine(Repo.Root, "Directory.Build.props"));
        var version = Regex.Match(props, "<Version>([^<]+)</Version>").Groups[1].Value;
        Assert.Equal("0.1.0", version);
        Assert.Equal(version, ZuvoSignClient.Version);
        Assert.Equal("zuvosign-dotnet/" + version, ZuvoSignClient.UserAgent);
        var changelog = File.ReadAllText(Path.Combine(Repo.Root, "CHANGELOG.md"));
        var first = Regex.Match(changelog, @"^## (\S+)", RegexOptions.Multiline).Groups[1].Value;
        Assert.Equal(version, first);
    }

    [Fact]
    public void The_build_under_test()
    {
        var framework = typeof(ZuvoSignClient).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName;
#if ZUVOSIGN_NETSTANDARD_BUILD
        Assert.Equal(".NETStandard,Version=v2.0", framework);
#else
        Assert.StartsWith(".NETCoreApp,Version=v1", framework, StringComparison.Ordinal);
#endif
    }
}
