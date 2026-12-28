using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Core
{
    /// <summary>
    /// 可选程序集只声明两端的连接方式。场景和会话分别创建实例，不向全局服务表发布对象。
    /// 在所有者的同一线程操作。提供方、连接、作用域以相反顺序归还，失败时继续清理余项。
    /// </summary>
    public sealed class ModuleConnections : IDisposable
    {
        private sealed class Pair
        {
            public string Id;
            public Type Left;
            public Type Right;
            public Delegate Factory;
            public Func<object, object, IDisposable> Connect;
        }

        private sealed class Port : IDisposable
        {
            private ModuleConnections _scope;
            internal readonly Type Key;
            internal readonly object Value;

            internal Port(ModuleConnections scope, Type key, object value)
            {
                _scope = scope;
                Key = key;
                Value = value;
            }

            internal void Forget() => _scope = null;
            public void Dispose() => _scope?.Withdraw(this);
        }

        private readonly struct Connection
        {
            public readonly Pair Definition;
            public readonly IDisposable Lease;
            public Connection(Pair definition, IDisposable lease)
            {
                Definition = definition;
                Lease = lease;
            }
        }

        // 这里只存静态方法与类型。即使禁用域重载，也不能从目录引用上一次游戏的人物。
        private static readonly SortedDictionary<string, Pair> Automatic = new(StringComparer.Ordinal);
        private readonly Dictionary<Type, Port> _ports = new();
        private readonly List<Pair> _pairs = new();
        private readonly List<Connection> _active = new();
        private bool _changing;
        private bool _disposed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetDeclarations() => Automatic.Clear();

        /// <summary>供可选程序集在 AfterAssembliesLoaded 声明，顺序由稳定 ID 决定。</summary>
        public static void Declare<TLeft, TRight>(string id, Func<TLeft, TRight, IDisposable> connect)
            where TLeft : class where TRight : class
        {
            var pair = Definition(id, connect);
            if (connect.Target != null || connect.GetInvocationList().Length != 1)
                throw new ArgumentException("An automatic connection must be a single static method.", nameof(connect));
            if (Automatic.TryGetValue(id, out var previous))
            {
                if (previous.Factory.Equals(connect)) return;
                throw new InvalidOperationException("Conflicting automatic connection: " + id);
            }
            Automatic.Add(id, pair);
        }

        /// <summary>所有者在初始化声明结束后创建作用域。测试和独立工具可只使用显式声明。</summary>
        public ModuleConnections(bool includeAutomatic = true)
        {
            if (includeAutomatic) _pairs.AddRange(Automatic.Values);
        }

        public int ActiveCount => _active.Count;
        public int ProviderCount => _ports.Count;

        public bool IsConnected(string id)
        {
            foreach (var link in _active)
                if (string.Equals(link.Definition.Id, id, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>在本作用域声明附加连接。可先提供任一端，也可先声明。</summary>
        public void Bind<TLeft, TRight>(string id, Func<TLeft, TRight, IDisposable> connect)
            where TLeft : class where TRight : class
        {
            CheckMutation();
            var pair = Definition(id, connect);
            foreach (var previous in _pairs)
            {
                if (!string.Equals(previous.Id, id, StringComparison.Ordinal)) continue;
                if (previous.Factory.Equals(connect)) return;
                throw new InvalidOperationException("Conflicting connection: " + id);
            }
            _changing = true;
            try
            {
                TryConnect(pair);
                _pairs.Add(pair);
            }
            finally { _changing = false; }
        }

        /// <summary>只借用对象，返回的句柄负责断开它的连接。对象生命周期由调用方管理。</summary>
        public IDisposable Offer<T>(T value) where T : class
        {
            CheckMutation();
            if (value == null) throw new ArgumentNullException(nameof(value));
            var type = typeof(T);
            if (_ports.ContainsKey(type))
                throw new InvalidOperationException("A provider already owns " + type.FullName);
            var port = new Port(this, type, value);
            _ports.Add(type, port);
            int before = _active.Count;
            _changing = true;
            try
            {
                foreach (var pair in _pairs)
                    if (pair.Left == type || pair.Right == type) TryConnect(pair);
                return port;
            }
            catch (Exception failure)
            {
                _ports.Remove(type);
                port.Forget();
                var errors = Disconnect(null, before);
                if (errors == null) throw;
                errors.Insert(0, failure);
                throw new AggregateException(errors);
            }
            finally { _changing = false; }
        }

        private static Pair Definition<TLeft, TRight>(string id, Func<TLeft, TRight, IDisposable> connect)
            where TLeft : class where TRight : class
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("A connection requires an id.", nameof(id));
            if (connect == null) throw new ArgumentNullException(nameof(connect));
            if (typeof(TLeft) == typeof(TRight)) throw new ArgumentException("Two distinct port types are required.");
            return new Pair
            {
                Id = id, Left = typeof(TLeft), Right = typeof(TRight), Factory = connect,
                Connect = (left, right) => connect((TLeft)left, (TRight)right)
            };
        }

        private void CheckMutation()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ModuleConnections));
            if (_changing) throw new InvalidOperationException("Reentrant module ownership change.");
        }

        private void TryConnect(Pair pair)
        {
            if (!_ports.TryGetValue(pair.Left, out var left) || !_ports.TryGetValue(pair.Right, out var right)) return;
            var lease = pair.Connect(left.Value, right.Value);
            if (lease == null) throw new InvalidOperationException("Connection did not return a lease: " + pair.Id);
            _active.Add(new Connection(pair, lease));
        }

        private void Withdraw(Port port)
        {
            if (_disposed || !_ports.TryGetValue(port.Key, out var current) || current != port) return;
            CheckMutation();
            _changing = true;
            try
            {
                _ports.Remove(port.Key);
                port.Forget();
                var errors = Disconnect(port.Key, 0);
                if (errors != null) throw new AggregateException(errors);
            }
            finally { _changing = false; }
        }

        private List<Exception> Disconnect(Type key, int first)
        {
            List<Exception> errors = null;
            for (int i = _active.Count - 1; i >= first; --i)
            {
                var link = _active[i];
                if (key != null && link.Definition.Left != key && link.Definition.Right != key) continue;
                _active.RemoveAt(i);
                try { link.Lease.Dispose(); }
                catch (Exception error) { (errors ??= new List<Exception>()).Add(error); }
            }
            return errors;
        }

        public void Dispose()
        {
            if (_disposed) return;
            CheckMutation();
            _disposed = true;
            foreach (var port in _ports.Values) port.Forget();
            _ports.Clear();
            _pairs.Clear();
            var errors = Disconnect(null, 0);
            if (errors != null) throw new AggregateException(errors);
        }
    }
}
