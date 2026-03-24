using System;
using System.Collections.Generic;
using UnityEngine;
using FarmCOOP.Utils;

namespace FarmCOOP.MonoBehaviours
{
    public class PlayerSyncManager : MonoBehaviour
    {
        public static PlayerSyncManager Instance { get; private set; }

        private Dictionary<int, GameObject> _remotePlayerObjects;
        private GameObject _localPlayerObject;
        private bool _playerFound = false;

        private void Awake()
        {
            Instance = this;
            _remotePlayerObjects = new Dictionary<int, GameObject>();
        }

        private void Start()
        {
            NetworkManager nm = NetworkManager.Instance;
            if (nm != null)
            {
                nm.OnPlayerJoined += OnPlayerJoined;
                nm.OnPlayerLeft += OnPlayerLeft;
                nm.OnPlayerPositionUpdated += OnPlayerPositionUpdated;
                nm.OnSessionEnded += OnSessionEnded;
            }
        }

        private void OnDestroy()
        {
            NetworkManager nm = NetworkManager.Instance;
            if (nm != null)
            {
                nm.OnPlayerJoined -= OnPlayerJoined;
                nm.OnPlayerLeft -= OnPlayerLeft;
                nm.OnPlayerPositionUpdated -= OnPlayerPositionUpdated;
                nm.OnSessionEnded -= OnSessionEnded;
            }
        }

        private void Update()
        {
            if (_localPlayerObject == null)
            {
                FindLocalPlayer();
            }

            // Обновляем интерполяцию для удалённых игроков
            List<int> toRemove = null;
            foreach (KeyValuePair<int, GameObject> kvp in _remotePlayerObjects)
            {
                if (kvp.Value == null)
                {
                    if (toRemove == null) toRemove = new List<int>();
                    toRemove.Add(kvp.Key);
                    continue;
                }
                RemotePlayerSync sync = kvp.Value.GetComponent<RemotePlayerSync>();
                if (sync != null)
                {
                    sync.UpdateInterpolation();
                }
            }

            // Очищаем null объекты
            if (toRemove != null)
            {
                foreach (int key in toRemove)
                    _remotePlayerObjects.Remove(key);
            }
        }

        public GameObject GetLocalPlayerObject()
        {
            if (_localPlayerObject == null)
                FindLocalPlayer();
            return _localPlayerObject;
        }

        private void FindLocalPlayer()
        {
            // Ищем Player по тегу
            _localPlayerObject = GameObject.FindGameObjectWithTag("Player");

            if (_localPlayerObject == null)
            {
                // Ищем по иерархии
                GameObject characters = GameObject.Find("Characters");
                if (characters != null)
                {
                    Transform playerTransform = characters.transform.Find("Player");
                    if (playerTransform != null)
                    {
                        _localPlayerObject = playerTransform.gameObject;
                    }
                }
            }

            if (_localPlayerObject != null && !_playerFound)
            {
                _playerFound = true;
                FarmCOOPPlugin.Log.LogInfo("[PlayerSync] Player найден: " + _localPlayerObject.name);
                LogPlayerStructure(_localPlayerObject);
            }
        }

        private void LogPlayerStructure(GameObject player)
        {
            FarmCOOPPlugin.Log.LogInfo("[PlayerSync] === Структура Player ===");
            LogChildrenRecursive(player.transform, 0, 2);
            FarmCOOPPlugin.Log.LogInfo("[PlayerSync] === Компоненты Player ===");
            Component[] comps = player.GetComponents<Component>();
            foreach (Component c in comps)
            {
                if (c != null)
                    FarmCOOPPlugin.Log.LogInfo("  [Component] " + c.GetType().FullName);
            }
        }

        private void LogChildrenRecursive(Transform parent, int depth, int maxDepth)
        {
            if (depth > maxDepth) return;
            string indent = new string(' ', depth * 2);
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                FarmCOOPPlugin.Log.LogInfo(indent + "- " + child.name +
                    " (children=" + child.childCount + ", active=" + child.gameObject.activeSelf + ")");
                LogChildrenRecursive(child, depth + 1, maxDepth);
            }
        }

        private void OnPlayerJoined(PlayerData player)
        {
            if (NetworkManager.Instance == null) return;
            if (player.PlayerId == NetworkManager.Instance.LocalPlayerId) return;

            FarmCOOPPlugin.Log.LogInfo("[PlayerSync] Создание модели для " +
                player.PlayerName + " (ID: " + player.PlayerId + ")");

            if (_remotePlayerObjects.ContainsKey(player.PlayerId))
            {
                // Уже существует
                return;
            }

            try
            {
                GameObject remotePlayer = CreateRemotePlayerObject(player);
                if (remotePlayer != null)
                {
                    _remotePlayerObjects[player.PlayerId] = remotePlayer;
                    FarmCOOPPlugin.Log.LogInfo("[PlayerSync] Модель создана успешно");
                }
            }
            catch (Exception ex)
            {
                FarmCOOPPlugin.Log.LogError("[PlayerSync] Ошибка создания модели: " + ex);
            }
        }

        private void OnPlayerLeft(int playerId)
        {
            FarmCOOPPlugin.Log.LogInfo("[PlayerSync] Удаление игрока ID: " + playerId);

            GameObject obj;
            if (_remotePlayerObjects.TryGetValue(playerId, out obj))
            {
                if (obj != null) Destroy(obj);
                _remotePlayerObjects.Remove(playerId);
            }
        }

        private void OnPlayerPositionUpdated(int playerId, Vector3 position, float rotY)
        {
            if (NetworkManager.Instance == null) return;
            if (playerId == NetworkManager.Instance.LocalPlayerId) return;

            GameObject obj;
            if (_remotePlayerObjects.TryGetValue(playerId, out obj) && obj != null)
            {
                RemotePlayerSync sync = obj.GetComponent<RemotePlayerSync>();
                if (sync != null)
                {
                    sync.SetTargetPosition(position, rotY);
                }
            }
        }

        private void OnSessionEnded()
        {
            foreach (KeyValuePair<int, GameObject> kvp in _remotePlayerObjects)
            {
                if (kvp.Value != null) Destroy(kvp.Value);
            }
            _remotePlayerObjects.Clear();
        }

        // ==========================================
        // СОЗДАНИЕ УДАЛЁННОГО ИГРОКА
        // ==========================================

        private GameObject CreateRemotePlayerObject(PlayerData player)
        {
            GameObject remotePlayer = null;

            if (_localPlayerObject != null)
            {
                try
                {
                    remotePlayer = ClonePlayerVisuals(_localPlayerObject, player);
                }
                catch (Exception ex)
                {
                    FarmCOOPPlugin.Log.LogWarning("[PlayerSync] Clone failed: " + ex.Message);
                    remotePlayer = null;
                }
            }

            if (remotePlayer == null)
            {
                remotePlayer = CreateCapsulePlayer(player);
            }

            RemotePlayerSync sync = remotePlayer.AddComponent<RemotePlayerSync>();
            sync.PlayerData = player;
            remotePlayer.transform.position = player.GetPosition();

            return remotePlayer;
        }

        /// <summary>
        /// Клонирует ТОЛЬКО визуальную часть Player (Rig с мешами и скинами)
        /// Не клонирует компоненты логики - создаёт чистый визуальный объект
        /// </summary>
        private GameObject ClonePlayerVisuals(GameObject original, PlayerData player)
        {
            // Создаём новый пустой GameObject
            GameObject clone = new GameObject("RemotePlayer_" + player.PlayerName + "_" + player.PlayerId);
            clone.tag = "Untagged";

            // Копируем только Rig (визуальная часть с мешами)
            Transform rigSource = original.transform.Find("Rig");
            if (rigSource == null)
            {
                // Ищем по другим именам
                for (int i = 0; i < original.transform.childCount; i++)
                {
                    Transform child = original.transform.GetChild(i);
                    if (child.name.ToLower().Contains("rig") ||
                        child.name.ToLower().Contains("model") ||
                        child.name.ToLower().Contains("mesh") ||
                        child.name.ToLower().Contains("body"))
                    {
                        rigSource = child;
                        break;
                    }
                }
            }

            if (rigSource != null)
            {
                // Клонируем Rig
                GameObject rigClone = Instantiate(rigSource.gameObject);
                rigClone.name = rigSource.name;
                rigClone.transform.SetParent(clone.transform);
                rigClone.transform.localPosition = rigSource.localPosition;
                rigClone.transform.localRotation = rigSource.localRotation;
                rigClone.transform.localScale = rigSource.localScale;

                // Удаляем ВСЕ скрипты из клонированного Rig (оставляем только рендереры)
                DestroyAllScriptsRecursive(rigClone);

                // Клонируем материалы чтобы скины были независимыми
                CloneMaterialsRecursive(rigClone);

                FarmCOOPPlugin.Log.LogInfo("[PlayerSync] Rig клонирован: " + rigSource.name);
            }
            else
            {
                FarmCOOPPlugin.Log.LogWarning("[PlayerSync] Rig не найден, пробую полный клон...");

                // Fallback: полный клон но с очисткой
                GameObject fullClone = Instantiate(original);
                fullClone.name = "temp_clone";

                // Удаляем ВСЕ скрипты
                DestroyAllScriptsRecursive(fullClone);

                // Переносим детей
                while (fullClone.transform.childCount > 0)
                {
                    Transform child = fullClone.transform.GetChild(0);
                    child.SetParent(clone.transform);
                }

                // Удаляем пустой клон
                Destroy(fullClone);

                // Клонируем материалы
                CloneMaterialsRecursive(clone);
            }

            // Копируем Animator если есть (для анимаций)
            CopyAnimatorOnly(original, clone);

            // Добавляем имя над головой
            AddNameLabel(clone, player.PlayerName);

            return clone;
        }

        /// <summary>
        /// Удаляет ВСЕ MonoBehaviour и Behaviour скрипты рекурсивно
        /// Оставляет только: Transform, Renderer, MeshFilter, SkinnedMeshRenderer, Animator
        /// </summary>
        private void DestroyAllScriptsRecursive(GameObject obj)
        {
            // Сначала обрабатываем детей
            for (int i = 0; i < obj.transform.childCount; i++)
            {
                DestroyAllScriptsRecursive(obj.transform.GetChild(i).gameObject);
            }

            // Удаляем все компоненты кроме разрешённых
            Component[] components = obj.GetComponents<Component>();
            foreach (Component comp in components)
            {
                if (comp == null) continue;

                Type type = comp.GetType();
                string typeName = type.Name;
                string fullName = type.FullName;

                // Оставляем только эти компоненты
                if (typeName == "Transform") continue;
                if (typeName == "MeshRenderer") continue;
                if (typeName == "SkinnedMeshRenderer") continue;
                if (typeName == "MeshFilter") continue;
                if (typeName == "Animator") continue;
                if (typeName == "Animation") continue;
                if (typeName == "LODGroup") continue;

                // Всё остальное уничтожаем
                try
                {
                    MonoBehaviour mb = comp as MonoBehaviour;
                    if (mb != null)
                    {
                        // Сначала отключаем чтобы не вызывался Update
                        mb.enabled = false;
                        Destroy(mb);
                        continue;
                    }

                    Behaviour beh = comp as Behaviour;
                    if (beh != null)
                    {
                        beh.enabled = false;
                        // Некоторые Behaviour нельзя удалить, просто отключаем
                        try { Destroy(beh); } catch { }
                        continue;
                    }

                    // CharacterController, Collider и прочая физика
                    Destroy(comp);
                }
                catch (Exception ex)
                {
                    // Некоторые компоненты нельзя удалить - игнорируем
                    FarmCOOPPlugin.Log.LogWarning("[PlayerSync] Cannot destroy " +
                        typeName + ": " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Клонирует материалы на всех рендерерах чтобы скины были независимыми
        /// </summary>
        private void CloneMaterialsRecursive(GameObject obj)
        {
            // SkinnedMeshRenderer
            SkinnedMeshRenderer[] skinRenderers = obj.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            foreach (SkinnedMeshRenderer smr in skinRenderers)
            {
                if (smr == null) continue;
                if (smr.sharedMaterials != null && smr.sharedMaterials.Length > 0)
                {
                    Material[] newMats = new Material[smr.sharedMaterials.Length];
                    for (int i = 0; i < smr.sharedMaterials.Length; i++)
                    {
                        if (smr.sharedMaterials[i] != null)
                        {
                            newMats[i] = new Material(smr.sharedMaterials[i]);
                        }
                    }
                    smr.materials = newMats;
                }

                // Также клонируем sharedMesh чтобы blendshapes были независимы
                if (smr.sharedMesh != null)
                {
                    smr.sharedMesh = Instantiate(smr.sharedMesh);
                }
            }

            // MeshRenderer
            MeshRenderer[] meshRenderers = obj.GetComponentsInChildren<MeshRenderer>(true);
            foreach (MeshRenderer mr in meshRenderers)
            {
                if (mr == null) continue;
                if (mr.sharedMaterials != null && mr.sharedMaterials.Length > 0)
                {
                    Material[] newMats = new Material[mr.sharedMaterials.Length];
                    for (int i = 0; i < mr.sharedMaterials.Length; i++)
                    {
                        if (mr.sharedMaterials[i] != null)
                        {
                            newMats[i] = new Material(mr.sharedMaterials[i]);
                        }
                    }
                    mr.materials = newMats;
                }
            }
        }

        /// <summary>
        /// Копирует только Animator (RuntimeAnimatorController) для анимаций
        /// </summary>
        private void CopyAnimatorOnly(GameObject source, GameObject target)
        {
            Animator sourceAnimator = source.GetComponent<Animator>();
            if (sourceAnimator == null)
            {
                // Ищем в детях
                sourceAnimator = source.GetComponentInChildren<Animator>(true);
            }

            if (sourceAnimator == null)
            {
                FarmCOOPPlugin.Log.LogWarning("[PlayerSync] Animator не найден на source");
                return;
            }

            // Проверяем есть ли уже Animator на target (мог скопироваться с Rig)
            Animator targetAnimator = target.GetComponent<Animator>();
            if (targetAnimator == null)
            {
                targetAnimator = target.GetComponentInChildren<Animator>(true);
            }

            if (targetAnimator != null)
            {
                // Уже есть, просто настраиваем
                if (sourceAnimator.runtimeAnimatorController != null)
                {
                    targetAnimator.runtimeAnimatorController = sourceAnimator.runtimeAnimatorController;
                }
                targetAnimator.applyRootMotion = false;
                targetAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                FarmCOOPPlugin.Log.LogInfo("[PlayerSync] Animator настроен (существующий)");
            }
            else
            {
                // Добавляем новый
                targetAnimator = target.AddComponent<Animator>();
                if (sourceAnimator.runtimeAnimatorController != null)
                {
                    targetAnimator.runtimeAnimatorController = sourceAnimator.runtimeAnimatorController;
                }
                if (sourceAnimator.avatar != null)
                {
                    targetAnimator.avatar = sourceAnimator.avatar;
                }
                targetAnimator.applyRootMotion = false;
                targetAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                FarmCOOPPlugin.Log.LogInfo("[PlayerSync] Animator добавлен (новый)");
            }
        }

        /// <summary>
        /// Добавляет имя над головой
        /// </summary>
        private void AddNameLabel(GameObject playerObj, string name)
        {
            float height = 2.2f;

            // Определяем высоту из рендереров
            Renderer[] renderers = playerObj.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length > 0)
            {
                float maxY = 0;
                foreach (Renderer r in renderers)
                {
                    if (r == null) continue;
                    float top = r.bounds.max.y - playerObj.transform.position.y;
                    if (top > maxY) maxY = top;
                }
                if (maxY > 0.5f) height = maxY + 0.3f;
            }

            GameObject labelObj = new GameObject("NameLabel_" + name);
            labelObj.transform.SetParent(playerObj.transform);
            labelObj.transform.localPosition = new Vector3(0, height, 0);

            TextMesh textMesh = labelObj.AddComponent<TextMesh>();
            textMesh.text = name;
            textMesh.characterSize = 0.08f;
            textMesh.fontSize = 56;
            textMesh.alignment = TextAlignment.Center;
            textMesh.anchor = TextAnchor.MiddleCenter;
            textMesh.color = new Color(1f, 1f, 1f, 0.9f);

            MeshRenderer mr = textMesh.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                mr.sortingOrder = 100;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }

            labelObj.AddComponent<BillboardLabel>();
        }

        /// <summary>
        /// Fallback — капсула если клонирование не удалось
        /// </summary>
        private GameObject CreateCapsulePlayer(PlayerData player)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = "RemotePlayer_" + player.PlayerName + "_" + player.PlayerId;
            go.transform.localScale = new Vector3(0.5f, 1f, 0.5f);

            Renderer renderer = go.GetComponent<Renderer>();
            if (renderer != null)
            {
                Material mat = new Material(Shader.Find("Standard"));
                mat.color = GetPlayerColor(player.PlayerId);
                renderer.material = mat;
            }

            // Удаляем коллайдер
            Collider col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);

            AddNameLabel(go, player.PlayerName);
            return go;
        }

        private Color GetPlayerColor(int playerId)
        {
            Color[] colors = new Color[]
            {
                new Color(0.2f, 0.5f, 1f),
                new Color(0.2f, 0.8f, 0.2f),
                new Color(1f, 0.3f, 0.3f),
                new Color(1f, 0.9f, 0.2f),
                new Color(0.2f, 0.9f, 0.9f),
                new Color(0.9f, 0.3f, 0.9f)
            };
            return colors[playerId % colors.Length];
        }
    }

    // ==========================================
    // Billboard - имя всегда лицом к камере
    // ==========================================
    public class BillboardLabel : MonoBehaviour
    {
        private void LateUpdate()
        {
            if (Camera.main != null)
            {
                transform.rotation = Quaternion.LookRotation(Camera.main.transform.forward);
            }
        }
    }

    // ==========================================
    // Синхронизация позиции удалённого игрока
    // ==========================================
    public class RemotePlayerSync : MonoBehaviour
    {
        public PlayerData PlayerData { get; set; }

        private Vector3 _targetPosition;
        private float _targetRotY;
        private Vector3 _velocity;
        private float _smoothTime = 0.15f;
        private bool _initialized = false;

        public void SetTargetPosition(Vector3 pos, float rotY)
        {
            if (!_initialized)
            {
                // Первая позиция — телепортируем сразу
                transform.position = pos;
                Vector3 euler = transform.eulerAngles;
                euler.y = rotY;
                transform.eulerAngles = euler;
                _initialized = true;
            }
            _targetPosition = pos;
            _targetRotY = rotY;
        }

        public void UpdateInterpolation()
        {
            if (!_initialized) return;

            // Плавное движение
            transform.position = Vector3.SmoothDamp(
                transform.position, _targetPosition, ref _velocity, _smoothTime);

            // Плавный поворот
            Vector3 currentRot = transform.eulerAngles;
            currentRot.y = Mathf.LerpAngle(currentRot.y, _targetRotY, Time.deltaTime * 10f);
            transform.eulerAngles = currentRot;

            // Простая анимация движения через Animator
            UpdateMovementAnimation();
        }

        private void UpdateMovementAnimation()
        {
            Animator animator = GetComponent<Animator>();
            if (animator == null)
                animator = GetComponentInChildren<Animator>();

            if (animator == null || animator.runtimeAnimatorController == null) return;

            try
            {
                float speed = _velocity.magnitude;
                bool isMoving = speed > 0.1f;

                // Пробуем разные имена параметров (зависит от конкретной игры)
                TrySetAnimatorFloat(animator, "Speed", speed);
                TrySetAnimatorFloat(animator, "speed", speed);
                TrySetAnimatorFloat(animator, "MoveSpeed", speed);
                TrySetAnimatorFloat(animator, "Velocity", speed);
                TrySetAnimatorBool(animator, "IsMoving", isMoving);
                TrySetAnimatorBool(animator, "isMoving", isMoving);
                TrySetAnimatorBool(animator, "Moving", isMoving);
                TrySetAnimatorBool(animator, "IsWalking", isMoving);
                TrySetAnimatorBool(animator, "Walk", isMoving);
                TrySetAnimatorBool(animator, "isGrounded", true);
                TrySetAnimatorBool(animator, "IsGrounded", true);
                TrySetAnimatorBool(animator, "Grounded", true);
            }
            catch { }
        }

        private void TrySetAnimatorFloat(Animator anim, string param, float value)
        {
            try
            {
                // Проверяем существование параметра
                foreach (AnimatorControllerParameter p in anim.parameters)
                {
                    if (p.name == param && p.type == AnimatorControllerParameterType.Float)
                    {
                        anim.SetFloat(param, value);
                        return;
                    }
                }
            }
            catch { }
        }

        private void TrySetAnimatorBool(Animator anim, string param, bool value)
        {
            try
            {
                foreach (AnimatorControllerParameter p in anim.parameters)
                {
                    if (p.name == param && p.type == AnimatorControllerParameterType.Bool)
                    {
                        anim.SetBool(param, value);
                        return;
                    }
                }
            }
            catch { }
        }
    }
}