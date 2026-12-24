using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace CrystalCoop
{
    // Lo que un jugador aprieta en un tick. Es lo único que viaja por la red durante la partida.
    internal struct Frame
    {
        public const int Size = 6;
        public const int StartDown = 1 << 17, BackDown = 1 << 18, SelectDown = 1 << 19;

        public int Bits;     // bits 0..16: InputState.Input; 17..19: botones que se leen "mantenidos"
        public sbyte X, Y;   // movimiento, -127..127
        public byte Done;    // último trabajo en segundo plano (cargas) que esta PC terminó

        public bool Has(int input) => (Bits & (1 << input)) != 0;

        public void Write(byte[] b, int o)
        {
            b[o] = (byte)Bits; b[o + 1] = (byte)(Bits >> 8); b[o + 2] = (byte)(Bits >> 16);
            b[o + 3] = (byte)X; b[o + 4] = (byte)Y; b[o + 5] = Done;
        }

        public static Frame Read(byte[] b, int o) =>
            new Frame { Bits = b[o] | b[o + 1] << 8 | b[o + 2] << 16, X = (sbyte)b[o + 3], Y = (sbyte)b[o + 4], Done = b[o + 5] };
    }

    // Conexión UDP entre las dos PCs. No sabe nada del juego.
    //   - saludo con control de versión y medición de ping
    //   - envío confiable de un bloque de datos (el save y la configuración al empezar)
    //   - intercambio de entradas por tick, repitiendo las que el otro todavía no confirmó
    internal sealed class NetPeer : IDisposable
    {
        private const uint MAGIC = 0x31434F43; // "COC1"
        private const byte HELLO = 1, WELCOME = 2, REJECT = 3, PING = 4, PONG = 5, BULK = 6, BULK_ACK = 7, INPUT = 8, BYE = 9;
        private const int CHUNK = 1100, WINDOW = 48, MAX_BULK = 64 * 1024 * 1024, MAX_FRAMES = 150, MAX_AHEAD = 600;
        public const int TimeoutMs = 10000;

        public readonly bool IsHost;
        private readonly string _version;
        private readonly Socket _socket;
        private readonly object _lock = new object();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly Thread _rx, _tx;
        private volatile bool _stop;
        private EndPoint _peer;
        private long _lastHeard;
        private uint _session;   // lo elige el host; descarta paquetes de conexiones viejas

        private bool _connected;
        public bool Connected { get { lock (_lock) return _connected; } }
        public string Error { get; private set; }

        private readonly Queue<double> _rtts = new Queue<double>();
        private long _lastPing;

        // bloque de datos
        private byte[] _bulkOut; private byte _bulkOutId; private int _bulkAcked; private long _bulkSentAt; private int _bulkSentTo;
        private byte[] _bulkIn; private byte _bulkInId; private int _bulkInNext; private byte[] _bulkReady;

        // entradas
        private byte _epoch; private bool _playing;
        private readonly Dictionary<int, Frame> _mine = new Dictionary<int, Frame>();
        private readonly Dictionary<int, Frame> _theirs = new Dictionary<int, Frame>();
        private int _mineLast, _peerHas, _theirsHave, _mineMin, _theirsMin;
        private int _hashTick = -1; private uint _hash; private int _peerHashTick = -1; private uint _peerHash;
        private bool _inputDirty;
        public long BytesSent;

        public NetPeer(bool host, string address, int port, string version)
        {
            IsHost = host;
            _version = version;
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            // Windows corta el socket con un error si el otro lado todavía no escucha: se desactiva (SIO_UDP_CONNRESET).
            try { _socket.IOControl(unchecked((int)0x9800000C), new byte[] { 0, 0, 0, 0 }, null); } catch { }
            _socket.ReceiveTimeout = 200;
            _socket.Bind(new IPEndPoint(IPAddress.Any, host ? port : 0));
            if (!host) _peer = new IPEndPoint(Resolve(address), port);
            else _session = (uint)Guid.NewGuid().GetHashCode() | 1;
            _rx = new Thread(Receive) { IsBackground = true, Name = "coop-rx" };
            _tx = new Thread(Transmit) { IsBackground = true, Name = "coop-tx" };
            _rx.Start();
            _tx.Start();
        }

        private static IPAddress Resolve(string address)
        {
            if (IPAddress.TryParse(address, out IPAddress ip)) return ip;
            foreach (IPAddress a in Dns.GetHostAddresses(address)) if (a.AddressFamily == AddressFamily.InterNetwork) return a;
            throw new ArgumentException("Dirección inválida: " + address);
        }

        // Ida y vuelta típica y peor caso reciente, en ms.
        public void Ping(out double typical, out double worst)
        {
            lock (_lock)
            {
                var l = new List<double>(_rtts);
                l.Sort();
                typical = l.Count == 0 ? 0 : l[l.Count / 2];
                worst = l.Count == 0 ? 0 : l[Math.Min(l.Count - 1, l.Count * 95 / 100)];
            }
        }

        // ---------------- bloque de datos ----------------

        public void SendBulk(byte[] data)
        {
            lock (_lock) { _bulkOut = data; _bulkOutId++; _bulkAcked = 0; _bulkSentTo = 0; _bulkSentAt = 0; }
        }

        public bool BulkDelivered { get { lock (_lock) return _bulkOut == null; } }

        public bool Receiving { get { lock (_lock) return _bulkIn != null; } }

        public byte[] TakeBulk()
        {
            lock (_lock) { byte[] r = _bulkReady; _bulkReady = null; return r; }
        }

        // ---------------- entradas ----------------

        // Empieza una partida: los primeros "delay" ticks van en blanco para los dos.
        public void Begin(byte epoch, int delay)
        {
            lock (_lock)
            {
                if (_epoch != epoch) _theirs.Clear(); // el otro pudo arrancar antes: sus entradas de esta partida se conservan
                _epoch = epoch;
                _mine.Clear();
                for (int t = 0; t < delay; t++) { _mine[t] = default(Frame); _theirs[t] = default(Frame); }
                _mineLast = delay - 1;
                _peerHas = delay - 1;
                _theirsHave = delay - 1;
                while (_theirs.ContainsKey(_theirsHave + 1)) _theirsHave++;
                _mineMin = _theirsMin = 0;
                _hashTick = _peerHashTick = -1;
                _playing = true;
            }
        }

        public void End() { lock (_lock) { _playing = false; _mine.Clear(); _theirs.Clear(); } }

        public void SetMine(int tick, Frame f)
        {
            lock (_lock)
            {
                _mine[tick] = f;
                if (tick > _mineLast) _mineLast = tick;
                _inputDirty = true;
                Monitor.PulseAll(_lock);
            }
        }

        public Frame Mine(int tick) { lock (_lock) return _mine.TryGetValue(tick, out Frame f) ? f : default(Frame); }

        public bool TryTheirs(int tick, int waitMs, out Frame f)
        {
            long until = _clock.ElapsedMilliseconds + waitMs;
            lock (_lock)
            {
                while (true)
                {
                    if (_theirs.TryGetValue(tick, out f)) return true;
                    long left = until - _clock.ElapsedMilliseconds;
                    if (left <= 0) return false;
                    Monitor.Wait(_lock, (int)left);
                }
            }
        }

        // Ya no hacen falta las entradas anteriores a este tick (las propias se guardan hasta que el otro las confirme).
        public void Forget(int before)
        {
            lock (_lock)
            {
                for (; _theirsMin < before; _theirsMin++) _theirs.Remove(_theirsMin);
                for (; _mineMin < before && _mineMin <= _peerHas; _mineMin++) _mine.Remove(_mineMin);
            }
        }

        public void SetHash(int tick, uint hash) { lock (_lock) { _hashTick = tick; _hash = hash; } }
        public bool PeerHash(out int tick, out uint hash) { lock (_lock) { tick = _peerHashTick; hash = _peerHash; return tick >= 0; } }

        // ---------------- hilos ----------------

        private void Transmit()
        {
            while (!_stop)
            {
                try
                {
                    lock (_lock)
                    {
                        if (!_inputDirty) Monitor.Wait(_lock, 5);
                        long now = _clock.ElapsedMilliseconds;
                        if (_connected && now - _lastHeard > TimeoutMs) Drop("Connection lost");
                        if (_peer == null || Error != null) { Monitor.Wait(_lock, 50); continue; }
                        if (!_connected)
                        {
                            if (!IsHost && now - _lastPing > 250)
                            {
                                _lastPing = now;
                                Send(HELLO, 0, w => WriteString(w, _version));
                            }
                            continue;
                        }
                        if (now - _lastPing > (_playing ? 500 : 100))
                        {
                            _lastPing = now;
                            Send(PING, 0, w => w.AddRange(BitConverter.GetBytes(_clock.Elapsed.TotalMilliseconds)));
                        }
                        SendBulkWindow(now);
                        if (_playing && (_inputDirty || now - _lastInput >= 15)) { _lastInput = now; SendInput(); }
                        _inputDirty = false;
                    }
                }
                catch (SocketException) { Thread.Sleep(20); }
                catch (ObjectDisposedException) { return; }
            }
        }
        private long _lastInput;

        private void SendInput()
        {
            int first = _peerHas + 1;
            int n = Math.Max(0, Math.Min(_mineLast - first + 1, MAX_FRAMES));
            Send(INPUT, 0, w =>
            {
                w.Add(_epoch);
                w.AddRange(BitConverter.GetBytes(_theirsHave));
                w.AddRange(BitConverter.GetBytes(_hashTick));
                w.AddRange(BitConverter.GetBytes(_hash));
                w.AddRange(BitConverter.GetBytes(first));
                var b = new byte[Frame.Size];
                for (int i = 0; i < n; i++) { (_mine.TryGetValue(first + i, out Frame f) ? f : default(Frame)).Write(b, 0); w.AddRange(b); }
            });
        }

        private void SendBulkWindow(long now)
        {
            if (_bulkOut == null) return;
            int total = (_bulkOut.Length + CHUNK - 1) / CHUNK;
            if (now - _bulkSentAt > 250) _bulkSentTo = _bulkAcked; // sin novedades: repetir desde lo último confirmado
            int limit = Math.Min(total, _bulkAcked + WINDOW);
            for (; _bulkSentTo < limit; _bulkSentTo++)
            {
                int i = _bulkSentTo, off = i * CHUNK, len = Math.Min(CHUNK, _bulkOut.Length - off);
                Send(BULK, 0, w =>
                {
                    w.Add(_bulkOutId);
                    w.AddRange(BitConverter.GetBytes(_bulkOut.Length));
                    w.AddRange(BitConverter.GetBytes(i));
                    w.AddRange(new ArraySegment<byte>(_bulkOut, off, len));
                });
                _bulkSentAt = now;
            }
        }

        private void Send(byte type, uint session, Action<List<byte>> body)
        {
            var w = new List<byte>(1300);
            w.AddRange(BitConverter.GetBytes(MAGIC));
            w.AddRange(BitConverter.GetBytes(_session));
            w.Add(type);
            body?.Invoke(w);
            byte[] p = w.ToArray();
            BytesSent += p.Length + 28;
            _socket.SendTo(p, _peer);
        }

        private static void WriteString(List<byte> w, string s) { byte[] b = Encoding.UTF8.GetBytes(s); w.Add((byte)Math.Min(255, b.Length)); w.AddRange(b); }
        private static string ReadString(byte[] b, int o, int n) { int len = Math.Min(b[o], n - o - 1); return Encoding.UTF8.GetString(b, o + 1, len); }

        private void Drop(string why)
        {
            _connected = false;
            _playing = false;
            Error = why;
            Monitor.PulseAll(_lock);
        }

        private void Receive()
        {
            var b = new byte[4096];
            while (!_stop)
            {
                int n;
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                try { n = _socket.ReceiveFrom(b, ref from); }
                catch (SocketException) { continue; }
                catch (ObjectDisposedException) { return; }
                if (n < 9 || BitConverter.ToUInt32(b, 0) != MAGIC) continue;
                try { lock (_lock) Handle(b, n, from); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { return; }
                catch (ArgumentException) { } // paquete cortado
                catch (IndexOutOfRangeException) { }
            }
        }

        private void Handle(byte[] b, int n, EndPoint from)
        {
            byte type = b[8];
            uint session = BitConverter.ToUInt32(b, 4);

            if (type == HELLO)
            {
                if (!IsHost || n < 10) return;
                if (_connected && !from.Equals(_peer)) return; // ya hay un amigo conectado
                string v = ReadString(b, 9, n);
                EndPoint old = _peer;
                _peer = from;
                if (v != _version) { Send(REJECT, 0, w => WriteString(w, _version)); _peer = old; return; }
                _connected = true;
                Error = null;
                _lastHeard = _clock.ElapsedMilliseconds;
                Send(WELCOME, 0, null);
                return;
            }
            if (_peer == null || !from.Equals(_peer)) return;
            if (type == WELCOME && !IsHost)
            {
                _session = session;
                _connected = true;
                _lastHeard = _clock.ElapsedMilliseconds;
                return;
            }
            if (type == REJECT && !IsHost && !_connected)
            {
                Error = "Different versions. Host: " + ReadString(b, 9, n) + ". You: " + _version;
                return;
            }
            if (!_connected || session != _session) return;
            _lastHeard = _clock.ElapsedMilliseconds;

            switch (type)
            {
                case PING:
                    var echo = new byte[8];
                    Buffer.BlockCopy(b, 9, echo, 0, 8);
                    Send(PONG, 0, w => w.AddRange(echo));
                    break;
                case PONG:
                    _rtts.Enqueue(_clock.Elapsed.TotalMilliseconds - BitConverter.ToDouble(b, 9));
                    while (_rtts.Count > 60) _rtts.Dequeue();
                    break;
                case BULK:
                    HandleBulk(b, n);
                    break;
                case BULK_ACK:
                    if (_bulkOut == null || b[9] != _bulkOutId) return;
                    int acked = BitConverter.ToInt32(b, 10);
                    if (acked > _bulkAcked) { _bulkAcked = acked; _bulkSentAt = _clock.ElapsedMilliseconds; }
                    if (_bulkSentTo < _bulkAcked) _bulkSentTo = _bulkAcked;
                    if (_bulkAcked * (long)CHUNK >= _bulkOut.Length) _bulkOut = null;
                    break;
                case INPUT:
                    HandleInput(b, n);
                    break;
                case BYE:
                    Drop("Your friend left");
                    break;
            }
        }

        private void HandleBulk(byte[] b, int n)
        {
            byte id = b[9];
            int len = BitConverter.ToInt32(b, 10), index = BitConverter.ToInt32(b, 14), size = n - 18;
            if (len <= 0 || len > MAX_BULK || index < 0 || size <= 0) return;
            if (id != _bulkInId) { _bulkInId = id; _bulkIn = new byte[len]; _bulkInNext = 0; }
            if (index == _bulkInNext && _bulkIn != null && _bulkIn.Length == len)
            {
                long off = index * (long)CHUNK;
                if (off + size > len || (size != CHUNK && off + size != len)) return;
                Buffer.BlockCopy(b, 18, _bulkIn, (int)off, size);
                _bulkInNext++;
                if (off + size == len) { _bulkReady = _bulkIn; _bulkIn = null; }
            }
            int next = _bulkInNext;
            Send(BULK_ACK, 0, w => { w.Add(id); w.AddRange(BitConverter.GetBytes(next)); });
        }

        private void HandleInput(byte[] b, int n)
        {
            byte epoch = b[9];
            if (epoch != _epoch)
            {
                // El otro entró a la partida nueva antes que esta PC: se guarda para cuando lleguemos.
                if (_playing || (byte)(epoch - _epoch) != 1) return;
                _theirs.Clear();
                _theirsHave = -1;
                _epoch = epoch;
            }
            int ack = BitConverter.ToInt32(b, 10), first = BitConverter.ToInt32(b, 22);
            if (_playing && ack > _peerHas && ack <= _mineLast) _peerHas = ack;
            int ht = BitConverter.ToInt32(b, 14);
            if (ht > _peerHashTick) { _peerHashTick = ht; _peerHash = BitConverter.ToUInt32(b, 18); }
            int count = (n - 26) / Frame.Size;
            for (int i = 0; i < count; i++)
            {
                int t = first + i;
                if (t <= _theirsHave || t > _theirsHave + MAX_AHEAD) continue;
                if (!_theirs.ContainsKey(t)) _theirs[t] = Frame.Read(b, 26 + i * Frame.Size);
            }
            while (_theirs.ContainsKey(_theirsHave + 1)) _theirsHave++;
            Monitor.PulseAll(_lock);
        }

        public void Dispose()
        {
            if (_stop) return;
            try { lock (_lock) if (_connected) for (int i = 0; i < 3; i++) Send(BYE, 0, null); } catch { }
            _stop = true;
            try { _socket.Close(); } catch { }
        }
    }
}
