using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace NG.Data
{
    /// <summary>
    /// Laddar alla definitioner med Addressables-etiketten "content" och slår upp dem via id.
    /// Nya objekt kräver ingen kodändring: importeraren märker dem automatiskt.
    /// </summary>
    public sealed class ContentDatabase
    {
        public const string ContentLabel = "content";

        // Samma id får finnas i olika sorter (t.ex. uppdraget "villa" och ett hus "villa"), så sorten ingår i nyckeln.
        readonly Dictionary<(string kind, string id), DefinitionBase> _byId = new Dictionary<(string, string), DefinitionBase>();
        AsyncOperationHandle<IList<DefinitionBase>> _handle;

        public bool IsLoaded { get; private set; }
        public IReadOnlyCollection<DefinitionBase> All => _byId.Values;

        public async Task LoadAsync()
        {
            _handle = Addressables.LoadAssetsAsync<DefinitionBase>(ContentLabel, Register);
            await _handle.Task;
            if (_handle.Status != AsyncOperationStatus.Succeeded)
                throw new InvalidOperationException($"Kunde inte ladda innehåll: {_handle.OperationException}");
            IsLoaded = true;
            Debug.Log($"[ContentDatabase] {_byId.Count} definitioner laddade.");
        }

        /// <summary>Innehållets sort. Hus, växter och affärer räknas alla som Placeable och måste ha olika id.</summary>
        public static string Kind(Type type) =>
            typeof(PlaceableDefinition).IsAssignableFrom(type) ? nameof(PlaceableDefinition) : type.Name;

        void Register(DefinitionBase def)
        {
            if (def == null) return;
            var key = (Kind(def.GetType()), def.Id);
            if (_byId.TryGetValue(key, out var existing) && existing != def)
            {
                Debug.LogError($"[ContentDatabase] Dubblett-id '{def.Id}': {existing.name} och {def.name}");
                return;
            }
            _byId[key] = def;
        }

        public T Get<T>(string id) where T : DefinitionBase
        {
            if (id != null && _byId.TryGetValue((Kind(typeof(T)), id), out var def) && def is T typed) return typed;
            Debug.LogWarning($"[ContentDatabase] Saknar {typeof(T).Name} med id '{id}'.");
            return null;
        }

        /// <summary>Som Get, men utan varning om id:t saknas.</summary>
        public bool TryGet<T>(string id, out T def) where T : DefinitionBase
        {
            def = id != null && _byId.TryGetValue((Kind(typeof(T)), id), out var d) ? d as T : null;
            return def != null;
        }

        public IEnumerable<T> AllOf<T>() where T : DefinitionBase
        {
            foreach (var def in _byId.Values)
                if (def is T typed) yield return typed;
        }

        public void Release()
        {
            if (_handle.IsValid()) Addressables.Release(_handle);
            _byId.Clear();
            IsLoaded = false;
        }
    }
}
