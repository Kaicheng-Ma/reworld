using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ReWorld.Bridge;
using ReWorld.Contracts;

namespace ReWorld.Game
{
    public sealed class CommandResult
    {
        public string Code { get; }
        public long Revision { get; }
        public string SaveStatus { get; }
        public string Message { get; }

        internal CommandResult(string code, long revision, string saveStatus, string message = null)
        {
            Code = code;
            Revision = revision;
            SaveStatus = saveStatus;
            Message = message;
        }
    }

    /// <summary>All event and command transactions originate on the Unity main thread.</summary>
    public sealed partial class GameEngine : IDisposable
    {
        private sealed class PendingCommit
        {
            internal readonly GameState State;
            internal readonly Task<string> Write;
            internal readonly JArray AckIds;
            internal readonly string CommandId;

            internal PendingCommit(GameState state, Task<string> write, JArray ackIds, string commandId)
            {
                State = state;
                Write = write;
                AckIds = ackIds;
                CommandId = commandId;
            }
        }

        private readonly int ownerThread = Thread.CurrentThread.ManagedThreadId;
        private readonly GameCatalog catalog;
        private readonly GameRules rules;
        private readonly WorldRules worldRules;
        private readonly GameSave save;
        private readonly IRealityProvider provider;
        private GameState committed;
        private PendingCommit pending;
        private JArray acknowledgements;
        private string saveStatus;
        private bool disposed;

        public RealityMode Mode => committed.mode;
        public long Revision => committed.revision;
        public string SaveStatus => saveStatus;
        public string LastEventError { get; private set; }
        public CommandResult LastCommandResult { get; private set; }
        public string LastCommandId { get; private set; }
        public IWorldRules WorldPort { get; set; }
        public string GameDate => CurrentDate().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private GameEngine(GameCatalog catalog, string directory, RealityMode mode, IRealityProvider provider, Func<bool> failWrite)
        {
            this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            this.provider = provider;
            rules = new GameRules(catalog);
            worldRules = new WorldRules(catalog);
            save = new GameSave(directory, mode, catalog, failWrite);
            committed = save.Initial;
            saveStatus = save.LoadStatus;
        }

        public static GameEngine OpenNormal(GameCatalog catalog, string directory, AndroidRealityProvider provider) =>
            new GameEngine(catalog, directory, RealityMode.NORMAL, provider ?? throw new ArgumentNullException(nameof(provider)), null);

        public JObject Snapshot()
        {
            CheckOwner();
            var snapshot = committed.Snapshot();
            foreach (var day in committed.dailyTasks)
                snapshot["dailyTasks"][day.Key]["activeSeconds"] = day.Value.ActiveSeconds;
            snapshot["saveStatus"] = saveStatus;
            snapshot["gameDate"] = GameDate;
            return snapshot;
        }

        public JObject DescribeBlueprint(string assetId)
        {
            CheckOwner();
            return rules.DescribeBlueprint(committed, assetId, CurrentDate(),
                assetId != null && WorldPort?.HasVisual(assetId) == true);
        }

        /// <summary>Runs the normal validator on a discarded draft, with no write or visible mutation.</summary>
        public CommandResult PreviewWorld(GameCommand command)
        {
            CheckOwner();
            if (command == null || string.IsNullOrEmpty(command.CommandId)) return Result("INVALID_FIELD");
            if (saveStatus == "RECOVERY_REQUIRED") return Result(saveStatus);
            if (command.ExpectedRevision != committed.revision) return Result("STALE_REVISION");
            return Result(worldRules.Apply(committed.Copy(), command, WorldPort, GameDate));
        }

        public CommandResult Submit(GameCommand command)
        {
            CheckOwner();
            if (command == null || !Guid.TryParseExact(command.CommandId, "D", out var guid) ||
                command.CommandId != guid.ToString("D")) return Result("INVALID_FIELD");
            if (committed.processedCommandIds.Contains(command.CommandId)) return Result("REPLAY");
            if (pending != null) return Result("BUSY");
            if (saveStatus == "RECOVERY_REQUIRED") return Result(saveStatus);
            if (command.ExpectedRevision != committed.revision) return Result("STALE_REVISION");
            var draft = committed.Copy();
            string code = worldRules.Apply(draft, command, WorldPort, GameDate);
            if (code != "OK") return Result(code);

            rules.Unlock(draft, CurrentDate());
            draft.processedCommandIds.Add(command.CommandId);
            Begin(draft, null, command.CommandId);
            return Result("PENDING");
        }

        /// <summary>Polls durable native data and acknowledges only events present in the committed save.</summary>
        public void Tick()
        {
            CheckOwner();
            if (saveStatus == "RECOVERY_REQUIRED") return;
            if (pending != null)
            {
                if (!pending.Write.IsCompleted) return;
                var completed = pending;
                pending = null;
                string error = completed.Write.GetAwaiter().GetResult();
                saveStatus = error == null ? "SAVED" : "FAILED";
                if (error == null)
                {
                    committed = completed.State;
                    if (completed.AckIds != null)
                    {
                        acknowledgements = completed.AckIds;
                        TraceNativeBatch("SAVED", acknowledgements.Count);
                    }
                }
                else if (completed.AckIds != null) TraceNativeBatch("SAVE_FAILED", completed.AckIds.Count);
                if (completed.CommandId != null)
                {
                    LastCommandId = completed.CommandId;
                    LastCommandResult = Result(error == null ? "OK" : "STORAGE_ERROR", error);
                }
                if (error != null) return;
            }

            if (acknowledgements != null)
            {
                var ack = provider.Request("ackEvents", new JObject { ["ids"] = acknowledgements.DeepClone() });
                LastEventError = ack.IsSuccess || ack.Code == "BUSY" ? null : $"ackEvents: {ack.Code}";
                if (ack.IsSuccess)
                {
                    TraceNativeBatch("ACKED", acknowledgements.Count);
                    acknowledgements = null;
                }
                return;
            }

            if (provider == null) return;
            var reply = provider.Request("readPendingEvents", new JObject { ["limit"] = 32 });
            if (!reply.IsSuccess)
            {
                LastEventError = reply.Code == "BUSY" ? null : $"readPendingEvents: {reply.Code}";
                return;
            }
            if (!(reply.Data?["events"] is JArray events))
            {
                LastEventError = "INVALID_RESPONSE";
                return;
            }
            if (events.Count > 0) ReadBatch(events);
        }

        private void ReadBatch(IEnumerable<JToken> batch)
        {
            var draft = committed.Copy();
            var ids = new JArray();
            bool dirty = false;
            LastEventError = null;
            foreach (var value in batch)
            {
                RealityEvent item;
                try { item = RealityEvent.Parse(value as JObject); }
                catch (Exception error) when (error is ContractException || error is JsonException)
                {
                    LastEventError = "INVALID_EVENT: " + error.Message;
                    break;
                }
                string code = rules.Apply(draft, item);
                if (code != "OK" && code != "REPLAY")
                {
                    LastEventError = $"{code}: sequence {item.Sequence}";
                    break;
                }
                dirty |= code == "OK";
                ids.Add(item.EventId);
            }
            // A bad item blocks its suffix. A valid prefix may commit and be acknowledged independently.
            if (dirty) Begin(draft, ids, null);
            else if (ids.Count > 0)
            {
                TraceNativeBatch("REPLAY", ids.Count);
                acknowledgements = ids;
            }
        }

        // Log the durable sequence and revision for candidate QA without exposing photo or location data.
        private void TraceNativeBatch(string phase, int count)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Mode == RealityMode.NORMAL)
                UnityEngine.Debug.Log($"REWORLD WP09 EVENT {phase} revision={committed.revision} seq={committed.lastEventSequence} count={count}");
#endif
        }

        private void Begin(GameState draft, JArray ids, string commandId)
        {
            draft.revision = checked(committed.revision + 1);
            draft.Validate(Mode);
            pending = new PendingCommit(draft, save.Offer(draft.Serialize()), ids, commandId);
            saveStatus = "PENDING";
        }

        private CommandResult Result(string code, string message = null) =>
            new CommandResult(code, committed.revision, saveStatus, message);

        private DateTime CurrentDate()
        {
            if (Mode == RealityMode.DEBUG && committed.debugDate != null)
                return GameCatalog.ParseDate(committed.debugDate);

            try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(committed.zoneId)).Date; }
            catch (TimeZoneNotFoundException) { return DateTime.UtcNow.Date; }
            catch (InvalidTimeZoneException) { return DateTime.UtcNow.Date; }
        }

        private void CheckOwner()
        {
            if (disposed) throw new ObjectDisposedException(nameof(GameEngine));
            if (Thread.CurrentThread.ManagedThreadId != ownerThread)
                throw new InvalidOperationException("GameEngine must be accessed on its owning thread.");
        }

        public void Dispose()
        {
            if (disposed) return;
            CheckOwner();
            disposed = true;
            // The writer drains its accepted transaction. A later process can replay any unacknowledged event.
            save.Dispose();
        }
    }
}
