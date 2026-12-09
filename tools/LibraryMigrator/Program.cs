using System.Diagnostics;
using System.Text;
using Organessonium.Models;
using Organessonium.Services;
using Organessonium.Services.MetadataEncryption;

namespace Organessonium.LibraryMigrator;

internal static class Program
{
    private const string Usage = """
        Organessônium | Migração da biblioteca
        Uso: Organessonium.LibraryMigrator.exe [--dados PASTA] [--backup PASTA] [--paralelo 1-8] [--limpar]

        Sem --limpar, baixa, verifica, reenvia e publica os índices, preservando as cópias anteriores.
        --limpar revalida uma migração concluída antes de remover os dados antigos comprovadamente dispensáveis.
        --dados indica a pasta de dados do Desktop. Por padrão, usa a pasta padrão do app.
        --backup indica onde guardar os arquivos originais. Por padrão, usa a pasta Backup ao lado do exe.
        --paralelo limita arquivos simultâneos. O padrão é 4. Apenas um arquivo grande por vez.
        Feche o Desktop e suspenda alterações nos outros dispositivos antes de executar.
        Ctrl+C interrompe. Execute novamente com os mesmos parâmetros para retomar.
        """;

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine(Usage);
            return 0;
        }

        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, eventArgs) => { eventArgs.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            var options = ReadOptions(args);
            EnsureDesktopClosed();
            var work = AppContext.BaseDirectory;
            using var checkpointLock = new FileStream(Path.Combine(work, "migracao.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            var store = options.Data == null ? new SettingsStore() : new SettingsStore(new DirectoryInfo(options.Data));
            var settings = store.Load();
            var channels = new[] { settings.NamesChannelId, settings.FoldersForumId, settings.AppsForumId, settings.SerialChannelId };
            if (string.IsNullOrWhiteSpace(settings.BotToken) || channels.Any(string.IsNullOrWhiteSpace))
                throw new MigrationException("Configure a conexão no Desktop antes de executar e informe --dados se usar outra pasta.");

            NetworkConfig.Current.Apply(settings.Proxy);
            using var discord = new DiscordApiClient(settings.BotToken.Trim());
            var registry = new AppRegistry(discord, store, settings);
            var keys = new EncryptionService(new DefaultEncryptionKeyProvider(), new CustomEncryptionKeyProvider(store));
            var backup = Path.GetFullPath(options.Backup ?? Path.Combine(work, "Backup"));
            var checkpoint = new MigrationCheckpoint(work, backup, MigrationCheckpoint.Key(string.Join("/", channels)));
            using var migration = new MigrationRun(checkpoint, registry, discord, settings, keys, MetadataCodec.ForStore(store), options.Parallel);
            return await migration.RunAsync(options.Cleanup, stop.Token) ? 0 : 1;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Console.WriteLine("Migração interrompida. Execute novamente para retomar.");
            return 130;
        }
        catch (MigrationException error)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
        catch (Exception error)
        {
            AppLogger.Error("LibraryMigrator", error);
            Console.Error.WriteLine($"Migração interrompida ({error.GetType().Name}). O estado registrado foi preservado. Consulte os logs locais.");
            return 1;
        }
        finally { Console.CancelKeyPress -= cancel; }
    }

    internal static void EnsureDesktopClosed()
    {
        var desktop = Process.GetProcessesByName("Organessonium");
        foreach (var process in desktop) process.Dispose();
        if (desktop.Length > 0)
            throw new MigrationException("Feche o Organessônium Desktop antes de continuar a migração.");
    }

    private static Options ReadOptions(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var cleanup = false;
        for (var i = 0; i < args.Length; i++)
        {
            var option = args[i];
            if (option == "--limpar")
            {
                cleanup = true;
                continue;
            }
            if (option is not ("--dados" or "--backup" or "--paralelo") || i + 1 >= args.Length ||
                args[i + 1].StartsWith("--", StringComparison.Ordinal) || !values.TryAdd(option, args[++i]))
                throw new MigrationException(Usage);
        }
        var workers = 4;
        if (values.TryGetValue("--paralelo", out var parallel) && (!int.TryParse(parallel, out workers) || workers is < 1 or > 8))
            throw new MigrationException("--paralelo deve ser um número de 1 a 8.");
        return new Options(values.GetValueOrDefault("--dados"), values.GetValueOrDefault("--backup"), workers, cleanup);
    }

    private sealed record Options(string? Data, string? Backup, int Parallel, bool Cleanup);
}

internal sealed class MigrationException(string message) : IOException(message);
