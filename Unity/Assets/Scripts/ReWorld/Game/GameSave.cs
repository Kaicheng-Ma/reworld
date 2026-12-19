using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using ReWorld.Contracts;

namespace ReWorld.Game
{
    /// <summary>A single background writer owns each mode's game save and its previous readable backup.</summary>
    internal sealed class GameSave : IDisposable
    {
        private sealed class Write
        {
            internal readonly string Json;
            internal readonly TaskCompletionSource<string> Result =
                new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal Write(string json) => Json = json;
        }

        private static readonly HashSet<string> Writers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly string path;
        private readonly BlockingCollection<Write> queue = new BlockingCollection<Write>(1);
        internal readonly GameState Initial;
        internal readonly string LoadStatus;
        private readonly Func<bool> failWrite;

        internal GameSave(string directory, RealityMode mode, GameCatalog catalog, Func<bool> failWrite)
        {
            string name = mode == RealityMode.NORMAL ? "normal" : "debug";
            path = Path.GetFullPath(Path.Combine(directory, $"game-v1.{name}.json"));
            this.failWrite = failWrite;
            lock (Writers)
                if (!Writers.Add(path)) throw new InvalidOperationException("A writer already owns this game save.");

            try
            {
                if (TryRead(path, mode, out var primary))
                {
                    Initial = primary;
                    LoadStatus = "SAVED";
                }
                else if (TryRead(path + ".bak", mode, out var backup))
                {
                    Initial = backup;
                    // A backup can lag Android acknowledgements, so recovery remains explicitly read-only.
                    LoadStatus = "RECOVERY_REQUIRED";
                }
                else if (File.Exists(path) || File.Exists(path + ".bak") || File.Exists(path + ".created"))
                {
                    throw new InvalidDataException("Game save is missing or invalid and no readable backup is available.");
                }
                else
                {
                    Initial = GameState.Create(catalog, mode, TimeZoneInfo.Local.Id);
                    LoadStatus = "IDLE";
                }
                new Thread(Run) { IsBackground = true, Name = "ReWorld-Save-" + mode }.Start();
            }
            catch
            {
                lock (Writers) Writers.Remove(path);
                queue.Dispose();
                throw;
            }
        }

        private static bool TryRead(string file, RealityMode mode, out GameState state)
        {
            state = null;
            try
            {
                string json = File.ReadAllText(file);
                var wire = RealityEvent.ReadJson(json);
                if (wire["schemaVersion"] == null || wire["mode"] == null || wire["processedEventIds"] == null ||
                    wire["dailyTasks"] == null || wire["balance"] == null || wire["world"] == null)
                    return false;
                var candidate = GameState.Deserialize(json);
                candidate.Validate(mode);
                state = candidate;
                return true;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is FormatException || error is JsonException || error is InvalidOperationException ||
                error is ArgumentException)
            {
                return false;
            }
        }

        internal Task<string> Offer(string json)
        {
            var write = new Write(json);
            if (!queue.TryAdd(write)) throw new InvalidOperationException("Only one game save may be in flight.");
            return write.Result.Task;
        }

        private void Run()
        {
            try
            {
                foreach (var item in queue.GetConsumingEnumerable())
                {
                    try
                    {
                        if (failWrite?.Invoke() == true) throw new IOException("Injected debug save failure.");
                        WriteAtomically(item.Json);
                        item.Result.TrySetResult(null);
                    }
                    catch (Exception error)
                    {
                        item.Result.TrySetResult(error.Message);
                    }
                }
            }
            finally
            {
                lock (Writers) Writers.Remove(path);
            }
        }

        private void WriteAtomically(string json)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            byte[] data = Encoding.UTF8.GetBytes(json);
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(data, 0, data.Length);
                stream.Flush(true);
            }

            // A marker makes loss of both files explicit on later startup, even when Android's queue is empty.
            string marker = path + ".created";
            if (!File.Exists(marker))
            {
                using var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.WriteByte(1);
                stream.Flush(true);
            }

            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path);
        }

        public void Dispose() => queue.CompleteAdding();
    }
}
