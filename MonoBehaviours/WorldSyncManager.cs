using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using FarmCOOP.Utils;

namespace FarmCOOP.MonoBehaviours
{
    public class WorldSyncManager : MonoBehaviour
    {
        public static WorldSyncManager Instance { get; private set; }

        private float _worldSyncInterval = 5f;
        private float _worldSyncTimer;
        private bool _initialSyncDone = false;

        // Категории объектов для синхронизации
        private static readonly string[] SYNC_TAGS = new string[]
        {
            "Interactable",
            "Item",
            "Pickup",
            "Tool",
        };

        // Имена объектов/пат��ерны для поиска
        private static readonly string[] SYNC_NAME_PATTERNS = new string[]
        {
            "Interactable",
            "Item_",
            "Pickup_",
            "Dropped",
            "Placed",
            "Crop",
            "Plant",
            "Animal",
        };

        private void Awake()
        {
            Instance = this;
        }

        private void Start()
        {
            NetworkManager nm = NetworkManager.Instance;
            if (nm != null)
            {
                nm.OnSessionStarted += OnSessionStarted;
                nm.OnSessionEnded += OnSessionEnded;
            }
        }

        private void OnDestroy()
        {
            NetworkManager nm = NetworkManager.Instance;
            if (nm != null)
            {
                nm.OnSessionStarted -= OnSessionStarted;
                nm.OnSessionEnded -= OnSessionEnded;
            }
        }

        private void Update()
        {
            NetworkManager nm = NetworkManager.Instance;
            if (nm == null || !nm.IsInSession || !nm.IsHost) return;

            _worldSyncTimer += Time.deltaTime;
            if (_worldSyncTimer >= _worldSyncInterval)
            {
                _worldSyncTimer = 0;
                BroadcastWorldState();
            }
        }

        private void OnSessionStarted()
        {
            _initialSyncDone = false;
            _worldSyncTimer = 0;

            NetworkManager nm = NetworkManager.Instance;
            if (nm != null && !nm.IsHost)
            {
                // Клиент запрашивает состояние мира
                RequestWorldSync();
            }
        }

        private void OnSessionEnded()
        {
            _initialSyncDone = false;
        }

        public void RequestWorldSync()
        {
            NetworkManager nm = NetworkManager.Instance;
            if (nm == null || nm.IsHost) return;

            FarmCOOPPlugin.Log.LogInfo("[WorldSync] Запрос синхронизации мира...");
            // Запрос отправляется через NetworkManager
            nm.SendWorldSyncRequest();
        }

        public List<WorldObjectData> CollectWorldState()
        {
            List<WorldObjectData> objects = new List<WorldObjectData>();

            try
            {
                // 1. Собираем по тегам
                foreach (string tag in SYNC_TAGS)
                {
                    try
                    {
                        GameObject[] tagged = GameObject.FindGameObjectsWithTag(tag);
                        foreach (GameObject obj in tagged)
                        {
                            if (obj == null) continue;
                            if (IsPlayerObject(obj)) continue;
                            objects.Add(new WorldObjectData(obj));
                        }
                    }
                    catch { } // Тег может не существовать
                }

                // 2. Собираем Interactables из иерархии
                GameObject[] allObjects = FindObjectsOfType<GameObject>();
                foreach (GameObject obj in allObjects)
                {
                    if (obj == null) continue;
                    if (IsPlayerObject(obj)) continue;

                    // Проверяем по паттернам имени
                    bool matchesPattern = false;
                    string objName = obj.name;
                    foreach (string pattern in SYNC_NAME_PATTERNS)
                    {
                        if (objName.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            matchesPattern = true;
                            break;
                        }
                    }

                    if (!matchesPattern) continue;

                    // Проверяем что не дубликат
                    string path = WorldObjectData.GetGameObjectPath(obj);
                    bool alreadyAdded = false;
                    foreach (WorldObjectData existing in objects)
                    {
                        if (existing.ObjectPath == path)
                        {
                            alreadyAdded = true;
                            break;
                        }
                    }
                    if (!alreadyAdded)
                    {
                        objects.Add(new WorldObjectData(obj));
                    }
                }

                // 3. Собираем объекты со специфичными компонентами игры
                CollectGameSpecificObjects(objects);
            }
            catch (Exception ex)
            {
                FarmCOOPPlugin.Log.LogError("[WorldSync] Ошибка сбора мира: " + ex.Message);
            }

            FarmCOOPPlugin.Log.LogInfo("[WorldSync] Собрано " + objects.Count + " объектов мира");
            return objects;
        }

        private void CollectGameSpecificObjects(List<WorldObjectData> objects)
        {
            try
            {
                // Ищем объекты из папки Environment и World в иерархии
                GameObject environment = GameObject.Find("Environment");
                if (environment != null)
                {
                    CollectChildrenRecursive(environment.transform, objects, 3);
                }

                GameObject world = GameObject.Find("World");
                if (world != null)
                {
                    CollectChildrenRecursive(world.transform, objects, 3);
                }

                // Ищем Interactables
                GameObject interactablesRoot = null;
                // Поиск корня Interactables в иерархии Player
                GameObject player = GameObject.FindGameObjectWithTag("Player");
                if (player != null)
                {
                    Transform interactables = player.transform.Find("Interactables");
                    if (interactables != null)
                    {
                        CollectChildrenRecursive(interactables, objects, 2);
                    }
                }
            }
            catch (Exception ex)
            {
                FarmCOOPPlugin.Log.LogWarning("[WorldSync] Game-specific collect error: " + ex.Message);
            }
        }

        private void CollectChildrenRecursive(Transform parent, List<WorldObjectData> objects, int maxDepth)
        {
            if (maxDepth <= 0 || parent == null) return;

            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (child == null) continue;

                GameObject obj = child.gameObject;
                if (IsPlayerObject(obj)) continue;

                // Добавляем только подвижные/интерактивные
                if (HasSyncableComponent(obj))
                {
                    string path = WorldObjectData.GetGameObjectPath(obj);
                    bool alreadyAdded = false;
                    foreach (WorldObjectData existing in objects)
                    {
                        if (existing.ObjectPath == path)
                        {
                            alreadyAdded = true;
                            break;
                        }
                    }
                    if (!alreadyAdded)
                    {
                        objects.Add(new WorldObjectData(obj));
                    }
                }

                CollectChildrenRecursive(child, objects, maxDepth - 1);
            }
        }

        private bool HasSyncableComponent(GameObject obj)
        {
            if (obj == null) return false;

            // Проверяем наличие Rigidbody или специфичных компонентов
            Component[] components = obj.GetComponents<Component>();
            foreach (Component comp in components)
            {
                if (comp == null) continue;
                string typeName = comp.GetType().Name;

                if (typeName == "Rigidbody" ||
                    typeName == "Interactable" ||
                    typeName.Contains("Item") ||
                    typeName.Contains("Pickup") ||
                    typeName.Contains("Crop") ||
                    typeName.Contains("Placeable") ||
                    typeName.Contains("Droppable"))
                {
                    return true;
                }
            }
            return false;
        }

        private bool IsPlayerObject(GameObject obj)
        {
            if (obj == null) return false;
            if (obj.CompareTag("Player")) return true;
            if (obj.name.StartsWith("RemotePlayer_")) return true;
            if (obj.name == "Player") return true;
            return false;
        }

        public void ApplyWorldState(List<WorldObjectData> worldObjects)
        {
            FarmCOOPPlugin.Log.LogInfo("[WorldSync] Применение состояния мира: " + worldObjects.Count + " объектов");

            int applied = 0;
            int notFound = 0;

            foreach (WorldObjectData objData in worldObjects)
            {
                try
                {
                    GameObject target = FindObjectByPath(objData.ObjectPath);
                    if (target != null)
                    {
                        objData.ApplyTo(target);
                        applied++;
                    }
                    else
                    {
                        // Попытка найти по имени
                        target = GameObject.Find(objData.ObjectName);
                        if (target != null)
                        {
                            objData.ApplyTo(target);
                            applied++;
                        }
                        else
                        {
                            notFound++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    FarmCOOPPlugin.Log.LogWarning("[WorldSync] Ошибка применения для " + objData.ObjectName + ": " + ex.Message);
                }
            }

            _initialSyncDone = true;
            FarmCOOPPlugin.Log.LogInfo("[WorldSync] Применено: " + applied + ", не найдено: " + notFound);
        }

        private GameObject FindObjectByPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;

            // Пытаемся найти по полному пути
            string[] parts = path.Split('/');
            if (parts.Length == 0) return null;

            // Ищем корневой объект
            GameObject root = GameObject.Find(parts[0]);
            if (root == null) return null;

            if (parts.Length == 1) return root;

            Transform current = root.transform;
            for (int i = 1; i < parts.Length; i++)
            {
                Transform child = current.Find(parts[i]);
                if (child == null) return null;
                current = child;
            }

            return current.gameObject;
        }

        public void BroadcastWorldState()
        {
            NetworkManager nm = NetworkManager.Instance;
            if (nm == null || !nm.IsHost) return;

            List<WorldObjectData> worldState = CollectWorldState();
            if (worldState.Count == 0) return;

            // Отправляем батчами по 50 объектов
            int batchSize = 50;
            for (int i = 0; i < worldState.Count; i += batchSize)
            {
                int count = Math.Min(batchSize, worldState.Count - i);
                List<WorldObjectData> batch = worldState.GetRange(i, count);
                byte[] batchData = WorldObjectData.SerializeBatch(batch);
                nm.BroadcastWorldData(batchData, i == 0, (i + count) >= worldState.Count);
            }
        }

        public void SendWorldStateToPlayer(int playerId)
        {
            NetworkManager nm = NetworkManager.Instance;
            if (nm == null || !nm.IsHost) return;

            List<WorldObjectData> worldState = CollectWorldState();
            if (worldState.Count == 0) return;

            int batchSize = 50;
            for (int i = 0; i < worldState.Count; i += batchSize)
            {
                int count = Math.Min(batchSize, worldState.Count - i);
                List<WorldObjectData> batch = worldState.GetRange(i, count);
                byte[] batchData = WorldObjectData.SerializeBatch(batch);
                nm.SendWorldDataToPlayer(playerId, batchData, (i + count) >= worldState.Count);
            }
        }
    }
}