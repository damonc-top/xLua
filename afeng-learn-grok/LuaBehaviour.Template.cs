using System;
using System.Collections.Generic;
using UnityEngine;
using XLua;

namespace GameEngine.Manager
{
    public class LuaBehaviour : MonoBehaviour
    {
        public static readonly Dictionary<string, GameObject> CreateObjs = new Dictionary<string, GameObject>();
        static readonly List<LuaBehaviour> Alive = new List<LuaBehaviour>();

        public string LuaPath;

        LuaTable _self;
        Action<LuaTable> _awake;
        Action<LuaTable> _start;
        Action<LuaTable> _update;
        Action<LuaTable> _lateUpdate;
        Action<LuaTable> _fixedUpdate;
        Action<LuaTable> _onDestroy;
        Action<LuaTable, bool> _onFocus;
        Action<LuaTable, bool> _onPause;
        Action<LuaTable> _onEscape;
        bool _bound;

        public LuaTable GetLuaTable() => _self;

        public static GameObject Create(string prefabName, string luaPath)
        {
            var ins = Instantiate(ResMgr.Instance.LoadPrefabSync(prefabName));
            AddLuaComponent(ins, luaPath);
            CreateObjs[prefabName] = ins;
            return ins;
        }

        public static LuaBehaviour GetBehaviour(string prefabName)
        {
            return CreateObjs.TryGetValue(prefabName, out var obj) ? obj.GetComponent<LuaBehaviour>() : null;
        }

        public static void DisposeBehaviour(string prefabName)
        {
            if (!CreateObjs.TryGetValue(prefabName, out var obj))
                return;
            CreateObjs.Remove(prefabName);
            if (obj != null)
                DestroyImmediate(obj);
        }

        public static LuaBehaviour AddLuaComponent(GameObject attach, string luaPath)
        {
            foreach (var b in attach.GetComponents<LuaBehaviour>())
            {
                if (b.LuaPath == luaPath)
                    return b;
            }

            var behaviour = attach.AddComponent<LuaBehaviour>();
            behaviour.Bind(luaPath);
            return behaviour;
        }

        public static void DisposeLuaTable()
        {
            for (int i = Alive.Count - 1; i >= 0; i--)
            {
                var b = Alive[i];
                if (b != null)
                    DestroyImmediate(b);
            }
            Alive.Clear();
        }

        public void Bind(string luaPath)
        {
            if (_bound)
                return;

            LuaPath = luaPath;
            _self = XLuaMgr.Instance.CreateByNew(LuaPath, this);
            _awake = _self.Get<Action<LuaTable>>("Awake");
            _start = _self.Get<Action<LuaTable>>("Start");
            _update = _self.Get<Action<LuaTable>>("Update");
            _lateUpdate = _self.Get<Action<LuaTable>>("LateUpdate");
            _fixedUpdate = _self.Get<Action<LuaTable>>("FixedUpdate");
            _onDestroy = _self.Get<Action<LuaTable>>("OnDestroy");
            _onFocus = _self.Get<Action<LuaTable, bool>>("OnApplicationFocus");
            _onPause = _self.Get<Action<LuaTable, bool>>("OnApplicationPause");
            _onEscape = _self.Get<Action<LuaTable>>("KeyEscape");

            enabled = _update != null || _onEscape != null;
            _bound = true;
            Alive.Add(this);
            _awake?.Invoke(_self);
        }

        void Start()
        {
            _start?.Invoke(_self);
        }

        void Update()
        {
            _update?.Invoke(_self);
            if (_onEscape != null && Input.GetKeyDown(KeyCode.Escape))
                _onEscape.Invoke(_self);
        }

        void LateUpdate()
        {
            _lateUpdate?.Invoke(_self);
        }

        void FixedUpdate()
        {
            _fixedUpdate?.Invoke(_self);
        }

        void OnApplicationFocus(bool hasFocus)
        {
            _onFocus?.Invoke(_self, hasFocus);
        }

        void OnApplicationPause(bool pauseStatus)
        {
            _onPause?.Invoke(_self, pauseStatus);
        }

        void OnDestroy()
        {
            try
            {
                _onDestroy?.Invoke(_self);
            }
            finally
            {
                Alive.Remove(this);
                _awake = _start = _update = _lateUpdate = _fixedUpdate = _onDestroy = _onEscape = null;
                _onFocus = _onPause = null;
                _self?.Dispose();
                _self = null;
                _bound = false;
            }
        }
    }
}
