using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace ClipRelay.Drive.Model
{
	internal sealed class RcloneClipboardDownloader(IConfiguration configuration, ILogger<RcloneClipboardDownloader> logger)
	{
		private const string RemotePathKey = "Drive:RcloneRemotePath";
		private const string ExecutablePathKey = "Drive:RcloneExecutablePath";
		private static readonly string DownloadRoot = Path.Combine(AppContext.BaseDirectory, "rclone");

		public Task<(string Name, byte[] Content)[]> DownloadIndexesAsync()
		{
			return DownloadAsync<(string Name, byte[] Content)[]>("indexes", async folder =>
			{
				await RunAsync("copy", GetRemotePath(), folder, indexFilesOnly: true).ConfigureAwait(false);
				var files = new List<(string Name, byte[] Content)>();
				foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
				{
					files.Add((Path.GetFileName(file), await File.ReadAllBytesAsync(file).ConfigureAwait(false)));
				}
				logger.LogInformation("Downloaded {IndexCount} clipboard index files ({ByteCount} bytes).",
					files.Count, files.Sum(file => (long)file.Content.Length));
				return files.ToArray();
			});
		}

		public Task<byte[]> DownloadItemAsync(string id)
		{
			return DownloadAsync("items", async folder =>
			{
				var remote = GetRemotePath();
				var source = remote.EndsWith(':') ? remote + id : remote + "/" + id;
				var destination = Path.Combine(folder, id);
				await RunAsync("copyto", source, destination, indexFilesOnly: false).ConfigureAwait(false);
				var content = await File.ReadAllBytesAsync(destination).ConfigureAwait(false);
				logger.LogInformation("Downloaded encrypted clipboard item {ClipboardItemId} ({ByteCount} bytes).", id, content.Length);
				return content;
			});
		}

		private async Task<T> DownloadAsync<T>(string category, Func<string, Task<T>> download)
		{
			// Start each transfer with an empty directory so removed remote indexes cannot reappear locally.
			var folder = Path.Combine(DownloadRoot, category, Guid.NewGuid().ToString("N"));
			try
			{
				Directory.CreateDirectory(folder);
				return await download(folder).ConfigureAwait(false);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
			{
				logger.LogWarning(e, "Could not download clipboard {Category} with rclone.", category);
				throw;
			}
			finally
			{
				try
				{
					if (Directory.Exists(folder))
					{
						foreach (var path in Directory.EnumerateFiles(folder))
						{
							File.Delete(path);
						}
						Directory.Delete(folder);
					}
				}
				catch (Exception e) when (e is IOException or UnauthorizedAccessException)
				{
					logger.LogWarning(e, "Could not remove rclone transfer directory {Directory}.", folder);
				}
			}
		}

		private string GetRemotePath()
		{
			var remote = configuration[RemotePathKey]?.Trim();
			if (string.IsNullOrEmpty(remote) || remote.IndexOf(':') < 2 || Path.IsPathFullyQualified(remote))
			{
				throw new InvalidOperationException($"{RemotePathKey} に rclone のリモート名とフォルダーを指定してください。例 onedrive:ClipRelay");
			}
			return remote.TrimEnd('/');
		}

		private string GetExecutablePath()
		{
			var configured = configuration[ExecutablePathKey]?.Trim();
			if (!string.IsNullOrEmpty(configured))
			{
				try
				{
					return Path.GetFullPath(configured, AppContext.BaseDirectory);
				}
				catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
				{
					throw new InvalidOperationException($"{ExecutablePathKey} に有効な rclone.exe のパスを指定してください。", e);
				}
			}

			var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
			foreach (var entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				var directory = entry.Trim('"');
				if (Path.IsPathFullyQualified(directory))
				{
					var executable = Path.Combine(directory, "rclone.exe");
					if (File.Exists(executable))
					{
						return executable;
					}
				}
			}

			throw new InvalidOperationException($"Windows の PATH に rclone.exe が見つかりません。{ExecutablePathKey} で実行ファイルを指定することもできます。");
		}

		private async Task RunAsync(string command, string source, string destination, bool indexFilesOnly)
		{
			var startInfo = new ProcessStartInfo
			{
				FileName = GetExecutablePath(),
				WorkingDirectory = AppContext.BaseDirectory,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardError = true
			};
			startInfo.ArgumentList.Add(command);
			startInfo.ArgumentList.Add("--ask-password=false");
			if (indexFilesOnly)
			{
				startInfo.ArgumentList.Add("--max-depth");
				startInfo.ArgumentList.Add("1");
				startInfo.ArgumentList.Add("--include");
				startInfo.ArgumentList.Add("/*.json");
				startInfo.ArgumentList.Add("--ignore-case");
			}
			startInfo.ArgumentList.Add("--");
			startInfo.ArgumentList.Add(source);
			startInfo.ArgumentList.Add(destination);

			using var process = new Process { StartInfo = startInfo };
			logger.LogInformation("Starting rclone {Command}. Executable: {ExecutablePath}", command, startInfo.FileName);
			var elapsed = Stopwatch.StartNew();
			try
			{
				process.Start();
			}
			catch (Win32Exception e)
			{
				logger.LogWarning(e, "Could not start rclone {Command}. Executable: {ExecutablePath}", command, startInfo.FileName);
				throw new InvalidOperationException($"rclone.exe を起動できません。配置先または {ExecutablePathKey} の設定を確認してください。", e);
			}

			var errorOutput = process.StandardError.ReadToEndAsync();
			await process.WaitForExitAsync().ConfigureAwait(false);
			var errors = (await errorOutput.ConfigureAwait(false)).Trim();
			elapsed.Stop();
			if (process.ExitCode == 0)
			{
				logger.LogInformation("rclone {Command} finished with exit code {ExitCode} in {ElapsedMilliseconds} ms.",
					command, process.ExitCode, elapsed.ElapsedMilliseconds);
				if (errors.Length > 0)
				{
					logger.LogDebug("rclone {Command} diagnostic output: {Output}", command, errors);
				}
				return;
			}

			logger.LogWarning("rclone {Command} failed with exit code {ExitCode} after {ElapsedMilliseconds} ms. {Error}",
				command, process.ExitCode, elapsed.ElapsedMilliseconds, errors);
			if (!indexFilesOnly && process.ExitCode == 4)
			{
				throw new FileNotFoundException("The clipboard item is not available on OneDrive.");
			}
			throw new InvalidOperationException($"rclone で OneDrive から取得できませんでした (終了コード {process.ExitCode})。");
		}
	}
}
