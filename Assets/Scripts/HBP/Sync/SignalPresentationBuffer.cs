using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace HBP.Sync
{
    /// <summary>Window-scoped exact data, with atomic revision publication and a hard allocation budget.</summary>
    public sealed class SignalPresentationBuffer
    {
        private readonly Dictionary<string, float[]> resources = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> received = new(StringComparer.Ordinal);
        private HashSet<string> pendingKeys;
        private SignalSnapshot pending;
        private SignalSnapshot matrix, graph;
        private SignalPresentationPart part;
        private bool comparisonPending;
        private long revision = -1, reservedTextures, reservedMetadata;
        private long matrixRevision = -1, graphRevision = -1, matrixBytes, graphBytes;
        public Guid Generation { get; private set; }
        public long BudgetBytes { get; }
        public SignalSnapshot Current { get; private set; }
        public bool IsComplete => Current != null && (part == SignalPresentationPart.All || (matrixRevision == revision && graphRevision == revision));
        public IReadOnlyDictionary<string, float[]> Resources => resources;
        public long ResourceBytes => resources.Values.Sum(v => (long)v.Length * 4);
        public event Action Progress;
        public event Action<bool> Loading;
        public event Action<SignalSnapshot> Published;
        public event Action<string> Failed;
        public event Action<string> PartFailed;

        public SignalPresentationBuffer(Guid generation, long budgetBytes = SignalSnapshot.DefaultBudgetBytes)
        {
            if (generation == Guid.Empty || budgetBytes < 16 * 1024 * 1024 || budgetBytes > SignalSnapshot.DefaultBudgetBytes) throw new ArgumentOutOfRangeException(nameof(budgetBytes));
            Generation = generation;
            BudgetBytes = budgetBytes;
        }

        public void Receive(SignalMessage message)
        {
            if (message.Generation != Generation || message.Revision < revision) return;
            Progress?.Invoke();
            switch (message.Kind)
            {
                case SignalMessageKind.Begin:
                    DiscardPending();
                    var previousRevision = revision;
                    revision = message.Revision;
                    part = message.Offset switch
                    {
                        0 => SignalPresentationPart.All,
                        (int)SignalPresentationPart.Matrix => SignalPresentationPart.Matrix,
                        (int)SignalPresentationPart.Graph => SignalPresentationPart.Graph,
                        _ => throw new InvalidDataException("Invalid Signals presentation part.")
                    };
                    if (message.Total != 0 && (part != SignalPresentationPart.Matrix || message.Total != 1))
                        throw new InvalidDataException("Invalid Signals comparison flag.");
                    comparisonPending = message.Total == 1;
                    if (part == SignalPresentationPart.All)
                    {
                        if (message.Key == "content") Current = null;
                        Loading?.Invoke(message.Key == "content");
                    }
                    else if (previousRevision != revision) Loading?.Invoke(false);

                    if (message.Body.Length != 0) ReadManifest(message);
                    break;
                case SignalMessageKind.Manifest:
                    if (message.Revision != revision) return;
                    ReadManifest(message);
                    break;
                case SignalMessageKind.Resource:
                    if (message.Revision != revision || pending == null) return;
                    ReceiveResource(message.Key, message.Offset, message.Total, message.Body, 0, message.Body.Length);
                    break;
                case SignalMessageKind.ResourceBatch:
                    if (message.Revision != revision || pending == null) return;
                    ReceiveResourceBatch(message.Body);
                    break;
                case SignalMessageKind.Commit:
                    if (message.Revision != revision || pending == null) return;
                    if (received.Count != 0 || pendingKeys.Any(key => !resources.ContainsKey(key))) throw new InvalidDataException("Signal presentation is incomplete.");
                    foreach (var cell in pending.Matrices.SelectMany(row => row.Cells))
                        if (cell.Resource.Length > 0 && resources[cell.Resource].LongLength != (long)cell.Rows * cell.Columns)
                            throw new InvalidDataException("Mismatched matrix resource dimensions.");
                    long vertices = Curves(pending).Where(c => c.Resource.Length > 0 && c.Enabled).Sum(c => (long)resources[c.Resource].Length / 3 * (c.HasShape ? 8 : 4));
                    foreach (var curve in Curves(pending))
                        if (curve.Resource.Length > 0 && resources[curve.Resource].Length % 3 != 0)
                            throw new InvalidDataException("Invalid curve resource dimensions.");
                    EnsureCapacity(0, checked(vertices * 96));
                    if (part == SignalPresentationPart.All)
                    {
                        Current = pending;
                    }
                    else
                    {
                        if (part == SignalPresentationPart.Matrix)
                        {
                            matrix = pending;
                            matrixRevision = comparisonPending ? -1 : revision;
                            matrixBytes = reservedTextures + reservedMetadata;
                        }
                        else
                        {
                            graph = pending;
                            graphRevision = revision;
                            graphBytes = checked(vertices * 96 + reservedMetadata);
                        }

                        Current = matrix != null && graph != null ? matrix.WithGraph(graph, revision) : pending;
                    }

                    pending = null;
                    pendingKeys = null;
                    reservedTextures = reservedMetadata = 0;
                    if (part != SignalPresentationPart.All) PruneResources();
                    Published?.Invoke(Current);
                    break;
                case SignalMessageKind.Error:
                    if (message.Revision == revision && message.Offset != 0 && message.Offset == (int)part)
                    {
                        DiscardPending();
                        if (part == SignalPresentationPart.Matrix && !comparisonPending) matrixRevision = revision;
                        else if (part == SignalPresentationPart.Graph) graphRevision = revision;
                        PartFailed?.Invoke(message.Key);
                        return;
                    }

                    ClearData();
                    Failed?.Invoke(message.Key);
                    break;
            }
        }

        public void StartSelection(Guid generation)
        {
            if (generation == Guid.Empty) throw new ArgumentOutOfRangeException(nameof(generation));
            Generation = generation;
            ClearData();
            revision = -1;
            Loading?.Invoke(true);
        }

        public bool DiscardRejectedPart()
        {
            if (part == SignalPresentationPart.All) return false;
            DiscardPending();
            return true;
        }

        private void ReceiveResourceBatch(byte[] body)
        {
            if (body.Length > SignalWire.PartBytes) throw new InvalidDataException("Signals resource batch exceeds capacity.");
            using var stream = new MemoryStream(body, false);
            using var reader = new BinaryReader(stream);
            int count = SignalSnapshotCodec.Count(reader, body.Length / (SignalWire.BatchEntryHeaderBytes + sizeof(float)));
            if (count == 0) throw new InvalidDataException("Empty Signals resource batch.");
            for (int i = 0; i < count; i++)
            {
                string key = Encoding.ASCII.GetString(SignalSnapshotCodec.Exact(reader, 64));
                int length = reader.ReadInt32();
                if (length <= 0 || length > stream.Length - stream.Position) throw new InvalidDataException("Truncated Signals resource batch.");
                ReceiveResource(key, 0, length, body, (int)stream.Position, length);
                stream.Position += length;
            }

            if (stream.Position != stream.Length) throw new InvalidDataException("Unexpected Signals resource batch data.");
        }

        private void ReceiveResource(string key, int offset, int total, byte[] body, int bodyOffset, int length)
        {
            if (key.Length != 64 || !pendingKeys.Contains(key) || total % 4 != 0 || offset % 4 != 0 || length % 4 != 0 || length > SignalWire.PartBytes || offset > total - length)
                throw new InvalidDataException("Invalid signal resource part.");
            if (offset == 0)
            {
                if (resources.ContainsKey(key)) throw new InvalidDataException("Duplicate signal resource.");
                EnsureCapacity(checked(2L * total));
                resources.Add(key, new float[total / 4]);
                received.Add(key, 0);
            }

            if (!received.TryGetValue(key, out int expected) || expected != offset || resources[key].Length * 4 != total)
                throw new InvalidDataException("Out-of-order signal resource.");
            Buffer.BlockCopy(body, bodyOffset, resources[key], offset, length);
            if (offset + length == total) received.Remove(key);
            else received[key] += length;
        }

        public void ClearData()
        {
            resources.Clear();
            received.Clear();
            pending = Current = matrix = graph = null;
            pendingKeys = null;
            matrixRevision = graphRevision = -1;
            matrixBytes = graphBytes = 0;
            reservedTextures = reservedMetadata = 0;
        }

        private void DiscardPending()
        {
            foreach (string key in received.Keys) resources.Remove(key);
            received.Clear();
            pending = null;
            pendingKeys = null;
            reservedTextures = reservedMetadata = 0;
            if (part != SignalPresentationPart.All) PruneResources();
        }

        private void ReadManifest(SignalMessage message)
        {
            reservedMetadata = checked((long)message.Body.Length * 16);
            EnsureCapacity(0);
            pending = SignalSnapshotCodec.Decode(message.Body);
            if (pending.Revision != revision) throw new InvalidDataException("Mismatched presentation revision.");
            if ((part == SignalPresentationPart.Matrix && pending.Graphs.Length != 0) || (part == SignalPresentationPart.Graph && pending.Matrices.Length != 0))
                throw new InvalidDataException("Unexpected content in a Signals presentation part.");
            pendingKeys = Required(pending).ToHashSet(StringComparer.Ordinal);
            PruneResources(includePending: true);
            reservedTextures = EstimateTextures(pending);
            EnsureCapacity(0);
        }

        private void PruneResources(bool includePending = false)
        {
            var needed = includePending ? new HashSet<string>(pendingKeys, StringComparer.Ordinal) : new HashSet<string>(StringComparer.Ordinal);
            if (part != SignalPresentationPart.All)
            {
                if (matrix != null) needed.UnionWith(Required(matrix));
                if (graph != null) needed.UnionWith(Required(graph));
            }

            foreach (string key in resources.Keys.Where(key => !needed.Contains(key)).ToArray()) resources.Remove(key);
        }

        private void EnsureCapacity(long incomingSamples, long pendingGraphBytes = 0)
        {
            // Reserve the multiplexed transport reassembly window as well as managed/native render copies.
            long retained = part switch
            {
                SignalPresentationPart.Matrix => graphBytes,
                SignalPresentationPart.Graph => matrixBytes,
                _ => 0
            };
            long activeOrReplacement = Math.Max(checked(matrixBytes + graphBytes), checked(retained + reservedTextures + pendingGraphBytes));
            if (checked(2 * ResourceBytes + activeOrReplacement + reservedMetadata + incomingSamples + 16L * 1024 * 1024) > BudgetBytes)
                throw new InvalidDataException("Signals exceed the memory capacity. Reduce the displayed content or smoothing on Desktop.");
        }

        public static IEnumerable<SignalCurve> Curves(SignalSnapshot s) => s.Graphs.SelectMany(g => Flatten(g.Curves));

        private static IEnumerable<SignalCurve> Flatten(IEnumerable<SignalCurve> roots)
        {
            foreach (var root in roots)
            {
                yield return root;
                foreach (var child in Flatten(root.Children)) yield return child;
            }
        }

        public static IEnumerable<string> Required(SignalSnapshot s) => Curves(s).Select(c => c.Resource).Concat(s.Matrices.SelectMany(row => row.Cells).Select(c => c.Resource)).Where(k => k.Length > 0).Distinct(StringComparer.Ordinal);

        private static long EstimateTextures(SignalSnapshot s)
        {
            long bytes = 0;
            foreach (var cell in s.Matrices.SelectMany(row => row.Cells).Where(c => c.Rows > 0 && c.Columns > 0))
            {
                long width = s.Smooth ? checked((cell.Columns - 1L) * s.SmoothingFactor + 1) : cell.Columns;
                long height = s.Smooth && s.Smooth2D ? checked((cell.Rows - 1L) * s.SmoothingFactor + 1) : cell.Rows;
                // Conservative halos and simultaneous Color32 upload buffers plus native textures.
                bytes = checked(bytes + (width + 2 * ((width + 253) / 254)) * (height + 2 * ((height + 253) / 254)) * 12);
            }

            return bytes;
        }
    }
}
