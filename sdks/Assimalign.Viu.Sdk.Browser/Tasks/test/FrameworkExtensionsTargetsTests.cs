using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

using Shouldly;
using Xunit;

namespace Assimalign.Viu.Sdk.Browser.Tasks.Tests;

/// <summary>
/// Pins the base SDK's hide of the Microsoft.NETCore.App shared framework's
/// <c>Microsoft.Extensions.*</c> assemblies (<c>Assimalign.Viu.Sdk.FrameworkExtensions.targets</c>).
/// Each case compiles a real <c>Microsoft.NET.Sdk</c> project that imports the targets file after the
/// .NET SDK's own targets, the same position the Viu SDK's <c>Sdk.targets</c> gives it.
/// </summary>
public sealed class FrameworkExtensionsTargetsTests
{
    private const string LoggerUserSource = """
        using Microsoft.Extensions.Logging;

        namespace FrameworkExtensionsConsumer;

        // Names a type the .NET 11 shared framework carries.
        internal sealed class LoggerUser(ILogger logger)
        {
            public ILogger Logger { get; } = logger;
        }
        """;

    [Fact]
    public async Task Build_WithFrameworkExtensionsType_ReportsCS0234()
    {
        using ConsumerProject fixture = new();
        fixture.WriteProject(sdk: "Microsoft.NET.Sdk", LoggerUserSource);

        (int exitCode, string output) = await fixture.BuildAsync();

        exitCode.ShouldNotBe(0, output);
        output.ShouldContain("CS0234");
    }

    [Fact]
    public async Task Build_WithHideTurnedOff_Succeeds()
    {
        using ConsumerProject fixture = new();
        fixture.WriteProject(sdk: "Microsoft.NET.Sdk", LoggerUserSource);

        (int exitCode, string output) = await fixture.BuildAsync("-p:ViuHideFrameworkExtensions=false");

        exitCode.ShouldBe(0, output);
    }

    [Fact]
    public async Task Build_WithAspNetCoreFramework_KeepsFrameworkExtensions()
    {
        // ASP.NET Core's public API is typed against the abstractions that only Microsoft.NETCore.App
        // carries since .NET 11, so a server host keeps them without opting out.
        using ConsumerProject fixture = new();
        fixture.WriteProject(sdk: "Microsoft.NET.Sdk.Web", LoggerUserSource);

        (int exitCode, string output) = await fixture.BuildAsync();

        exitCode.ShouldBe(0, output);
    }

    private sealed class ConsumerProject : IDisposable
    {
        private readonly string repositoryDirectory;

        internal ConsumerProject()
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Assimalign.Viu.slnx")))
            {
                directory = directory.Parent;
            }

            repositoryDirectory = directory?.FullName ?? throw new InvalidOperationException("Repository not found.");
            DirectoryPath = Path.Combine(repositoryDirectory, "_out", "framework-extensions-target-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            // Isolate the consumer from the repository's own Directory.Build.* files, which import the
            // same targets and would hide the import under test.
            File.WriteAllText(Path.Combine(DirectoryPath, "Directory.Build.props"), "<Project />");
            File.WriteAllText(Path.Combine(DirectoryPath, "Directory.Build.targets"), "<Project />");
        }

        internal string DirectoryPath { get; }

        internal void WriteProject(string sdk, string source)
        {
            string targetsPath = SecurityElement.Escape(Path.Combine(
                repositoryDirectory, "sdks", "Assimalign.Viu.Sdk", "Targets", "Assimalign.Viu.Sdk.FrameworkExtensions.targets"))!;
            File.WriteAllText(Path.Combine(DirectoryPath, "FrameworkExtensionsConsumer.csproj"), $$"""
                <Project>
                  <Import Sdk="{{sdk}}" Project="Sdk.props" />
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <OutputType>Library</OutputType>
                    <ImplicitUsings>disable</ImplicitUsings>
                  </PropertyGroup>
                  <Import Sdk="{{sdk}}" Project="Sdk.targets" />
                  <Import Project="{{targetsPath}}" />
                </Project>
                """);
            File.WriteAllText(Path.Combine(DirectoryPath, "LoggerUser.cs"), source);
        }

        internal async Task<(int ExitCode, string Output)> BuildAsync(params string[] properties)
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(3));
            ProcessStartInfo start = new(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = DirectoryPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            List<string> arguments = ["build", "FrameworkExtensionsConsumer.csproj", "-nologo", "-v:minimal", "-nr:false"];
            arguments.AddRange(properties);
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using Process process = Process.Start(start)!;
            Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            Task<string> error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await output + await error);
        }

        public void Dispose() => Directory.Delete(DirectoryPath, recursive: true);
    }
}
