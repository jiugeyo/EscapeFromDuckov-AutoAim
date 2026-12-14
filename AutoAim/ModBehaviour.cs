using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Duckov.Utilities;
using ItemStatsSystem;
using UnityEngine;

namespace AutoAim
{
    /// <summary>
    /// 子弹自动追踪 MOD 主入口。
    /// 通过向 ItemAgent_Gun 写入隐藏的瞄准覆盖点，让枪械自身射击管线沿
    /// “枪口 -> 跟踪点”方向开火，枪械原有的散射仍会叠加在最终方向上。
    /// </summary>
    public class ModBehaviour : Duckov.Modding.ModBehaviour
    {
        private const string ConfigFileName = "AutoAimConfig.json";
        private const float ScanInterval = 0.35f;
        private const float StickyRadiusScale = 1.1f;
        private const float StickySwitchRatioSq = 0.49f;
        private const int MaxTopCandidates = 5;
        private const int MaxLosChecks = MaxTopCandidates + 1;
        private const int InitialOverlapBufferSize = 256;
        private const int MaxOverlapBufferSize = 4096;
        private const int RayHitBufferSize = 16;
        private const int WindowId = 19283;
        private const float StatsInterval = 0.4f;
        private const float PanelWidth = 460f;

        private static readonly FieldInfo OverrideField = typeof(ItemAgent_Gun).GetField(
            "overrideShootPoint",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private static readonly KeyCode[] BindableKeys = BuildBindableKeys();

        private enum BindTarget
        {
            None,
            Panel,
            Toggle
        }

        private sealed class TargetCandidate
        {
            public CharacterMainControl character;
            public readonly List<Collider> colliders = new List<Collider>(8);
            public bool hasBounds;
            public Bounds bounds;
            public Vector3 coarseCenter;
            public float coarseRadius;
        }

        private struct TargetOption
        {
            public TargetCandidate candidate;
            public Vector3 point;
            public Vector3 screen;
            public float distSq;
        }

        private AutoAimConfig _config = new AutoAimConfig();
        private string _configPath;
        private bool _dirty;
        private float _saveTimer;

        private ItemAgent_Gun _trackedGun;
        private bool _overrideFieldWarned;
        private bool _faulted;

        private readonly List<TargetCandidate> _candidates = new List<TargetCandidate>(32);
        private readonly List<TargetCandidate> _candidatePool = new List<TargetCandidate>(32);
        private readonly Dictionary<CharacterMainControl, TargetCandidate> _candidateMap =
            new Dictionary<CharacterMainControl, TargetCandidate>(32);
        private readonly TargetOption[] _top = new TargetOption[MaxTopCandidates];
        private readonly TargetOption[] _options = new TargetOption[MaxLosChecks];

        private Collider[] _overlapBuffer = new Collider[InitialOverlapBufferSize];
        private readonly RaycastHit[] _rayHits = new RaycastHit[RayHitBufferSize];
        private bool _growOverlapBuffer;

        private int _damageReceiverMask;
        private int _blockBulletMask;
        private bool _layersFetched;
        private bool _layersWarned;

        private float _scanTimer;
        private TargetCandidate _currentCandidate;
        private CharacterMainControl _currentCharacter;
        private bool _hasTarget;
        private Vector3 _targetPoint;
        private Vector3 _targetScreenPoint;
        private Vector2 _aimScreen;

        private Vector3 _debugStartWorld;
        private Vector3 _debugEndWorld;
        private Camera _debugCamera;

        private bool _panelOpen;
        private BindTarget _rebindTarget;
        private Rect _panelRect;
        private bool _inputDisabledForPanel;
        private float _timeScaleBeforePanel = 1f;
        private bool _cursorVisibleBeforePanel = true;
        private CursorLockMode _cursorLockBeforePanel = CursorLockMode.None;

        private int _frameProjections;
        private int _frameRaycasts;
        private int _frameLinecasts;
        private int _accumFrames;
        private int _accumScans;
        private float _accumProjections;
        private float _accumRaycasts;
        private float _accumLinecasts;
        private float _accumScanMs;
        private float _statsTimer;
        private string _statsText = string.Empty;
        private float _lastScanMs;
        private int _lastScanCandidateCount;

        private AutoAimHud _hud;
        private Texture2D _circleTex;
        private Texture2D _lineTex;
        private Texture2D _ringIcon;
        private Font _font;
        private GUIStyle _windowStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _valueStyle;
        private GUIStyle _wrapStyle;
        private GUIStyle _buttonStyle;
        private GUIStyle _toggleStyle;

        private void Awake()
        {
            _configPath = Path.Combine(Application.persistentDataPath, ConfigFileName);
            LoadConfig();
            BuildGuiAssets();

            float width = Mathf.Min(PanelWidth, Mathf.Max(300f, Screen.width - 20f));
            float height = Mathf.Clamp(Screen.height - 40f, 360f, 620f);
            _panelRect = new Rect(
                Mathf.Max(10f, (Screen.width - width) * 0.5f),
                Mathf.Max(10f, (Screen.height - height) * 0.5f),
                width,
                height);

            _hud = gameObject.AddComponent<AutoAimHud>();
            _hud.Initialize(this);

            if (OverrideField == null)
            {
                _faulted = true;
                Debug.LogError("[AutoAim] 未找到 ItemAgent_Gun.overrideShootPoint 字段，自动追踪已禁用（设置面板仍可用）。");
            }

            Debug.Log("[AutoAim] 已加载 v1.1.1。配置文件: " + _configPath);
        }

        private void OnDisable()
        {
            Cleanup();
        }

        private void OnDestroy()
        {
            Cleanup();
            if (_hud != null)
            {
                _hud.enabled = false;
                _hud = null;
            }
            if (_circleTex != null) Destroy(_circleTex);
            if (_lineTex != null) Destroy(_lineTex);
            if (_ringIcon != null) Destroy(_ringIcon);
            if (_font != null) Destroy(_font);
            _circleTex = null;
            _lineTex = null;
            _ringIcon = null;
            _font = null;
        }

        private void Cleanup()
        {
            if (_panelOpen)
            {
                ClosePanel();
            }
            else if (_dirty)
            {
                _dirty = false;
                SaveConfig();
            }
            ClearOverride();
            ClearCandidates();
            ClearTargetState();
            _trackedGun = null;
            if (_hud != null) _hud.enabled = false;
        }

        private void Update()
        {
            _frameProjections = 0;
            _frameRaycasts = 0;
            _frameLinecasts = 0;

            if (_rebindTarget != BindTarget.None)
            {
                HandleRebind();
            }
            else
            {
                HandleHotkeys();
            }

            if (_dirty)
            {
                _saveTimer -= Time.unscaledDeltaTime;
                if (_saveTimer <= 0f)
                {
                    _dirty = false;
                    SaveConfig();
                }
            }

            if (_panelOpen)
            {
                _aimScreen = Input.mousePosition;
                ClearOverride();
                ClearTargetState();
                UpdateHudState();
                return;
            }

            if (Time.timeScale <= 0f)
            {
                ClearOverride();
                ClearTargetState();
                UpdateHudState();
                return;
            }

            if (_faulted)
            {
                ClearOverride();
                ClearTargetState();
            }
            else
            {
                try
                {
                    UpdateTracking();
                }
                catch (Exception e)
                {
                    FailTracking(e);
                }
            }

            UpdateHudState();
            AccumulateStats();
        }

        private void LateUpdate()
        {
            if (_panelOpen)
            {
                // 设置面板打开期间阻止游戏接管/隐藏鼠标。
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
        }

        private void HandleHotkeys()
        {
            if (Input.GetKeyDown((KeyCode)_config.panelKey))
            {
                TogglePanel();
            }
            if (Input.GetKeyDown((KeyCode)_config.toggleKey))
            {
                ToggleEnabled();
            }
            if (_panelOpen && Input.GetKeyDown(KeyCode.Escape))
            {
                ClosePanel();
            }
        }

        private void HandleRebind()
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                _rebindTarget = BindTarget.None;
                return;
            }

            for (int i = 0; i < BindableKeys.Length; i++)
            {
                KeyCode key = BindableKeys[i];
                if (!Input.GetKeyDown(key)) continue;

                int oldPanel = _config.panelKey;
                int oldToggle = _config.toggleKey;
                if (_rebindTarget == BindTarget.Panel)
                {
                    if ((int)key == oldToggle) _config.toggleKey = oldPanel;
                    _config.panelKey = (int)key;
                }
                else
                {
                    if ((int)key == oldPanel) _config.panelKey = oldToggle;
                    _config.toggleKey = (int)key;
                }
                _config.Clamp();
                _rebindTarget = BindTarget.None;
                MarkDirty();
                return;
            }
        }

        private void ToggleEnabled()
        {
            _config.enabled = !_config.enabled;
            MarkDirty();
            if (_config.enabled)
            {
                _scanTimer = 0f;
            }
            else
            {
                ClearOverride();
                ClearTargetState();
            }
        }

        private void TogglePanel()
        {
            if (_panelOpen) ClosePanel();
            else OpenPanel();
        }

        private void OpenPanel()
        {
            if (_panelOpen) return;
            _panelOpen = true;
            _rebindTarget = BindTarget.None;

            _timeScaleBeforePanel = Time.timeScale;
            Time.timeScale = 0f;

            _inputDisabledForPanel = true;
            InputManager.DisableInput(gameObject);

            _cursorVisibleBeforePanel = Cursor.visible;
            _cursorLockBeforePanel = Cursor.lockState;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;

            ClearOverride();
            ClearCandidates();
            ClearTargetState();
            ResetStatsAccumulators();
            _aimScreen = Input.mousePosition;
        }

        private void ClosePanel()
        {
            if (!_panelOpen) return;
            _panelOpen = false;
            _rebindTarget = BindTarget.None;

            if (_inputDisabledForPanel)
            {
                _inputDisabledForPanel = false;
                InputManager.ActiveInput(gameObject);
            }

            if (Time.timeScale == 0f)
            {
                Time.timeScale = _timeScaleBeforePanel;
            }

            Cursor.visible = _cursorVisibleBeforePanel;
            Cursor.lockState = _cursorLockBeforePanel;

            SaveConfig();
            _dirty = false;
            _scanTimer = 0f;
            ResetStatsAccumulators();
        }

        private void UpdateTracking()
        {
            LevelManager level = LevelManager.Instance;
            CharacterMainControl main = level != null ? level.MainCharacter : null;
            if (main == null)
            {
                ClearOverride();
                _trackedGun = null;
                ClearCandidates();
                ClearTargetState();
                return;
            }

            ItemAgent_Gun gun = main.GetGun();
            if (!ReferenceEquals(gun, _trackedGun))
            {
                ClearOverride();
                _trackedGun = gun;
                ClearCandidates();
                ClearTargetState();
                _scanTimer = 0f;
            }

            if (!_config.enabled || gun == null || _faulted)
            {
                ClearOverride();
                ClearTargetState();
                return;
            }

            Health mainHealth = main.Health;
            if (mainHealth == null || mainHealth.IsDead)
            {
                ClearOverride();
                ClearTargetState();
                return;
            }

            if (_config.adsOnly && !main.IsInAdsInput)
            {
                ClearOverride();
                ClearTargetState();
                return;
            }

            GameCamera gameCamera = level.GameCamera;
            Camera cam = gameCamera != null ? gameCamera.renderCamera : null;
            if (cam == null)
            {
                ClearOverride();
                ClearTargetState();
                return;
            }

            InputManager input = level.InputManager;
            Vector2 aim = input != null ? input.AimScreenPoint : (Vector2)Input.mousePosition;
            _aimScreen = aim;

            float radiusPx = Mathf.Max(4f, Screen.height * (_config.rangePercent * 0.01f));
            EnsureLayerMasks();

            _scanTimer -= Time.deltaTime;
            if (_scanTimer <= 0f)
            {
                _scanTimer = ScanInterval;
                RefreshCandidates(main, gun);
            }

            if (FindTarget(main, gun, cam, aim, radiusPx))
            {
                Vector3 finalPoint = ApplyLead(main, gun, _currentCandidate, _targetPoint);
                if (!ApplyOverride(gun, finalPoint))
                {
                    ClearOverride();
                    ClearTargetState();
                    return;
                }

                _targetPoint = finalPoint;
                Vector3 finalScreen = cam.WorldToScreenPoint(finalPoint);
                _frameProjections++;
                if (finalScreen.z > 0f)
                {
                    _targetScreenPoint = finalScreen;
                }
                _hasTarget = true;
                _debugStartWorld = GetMuzzle(gun, main);
                _debugEndWorld = finalPoint;
                _debugCamera = cam;
            }
            else
            {
                ClearOverride();
                ClearTargetState();
            }
        }

        private void FailTracking(Exception e)
        {
            if (!_faulted)
            {
                _faulted = true;
                Debug.LogError("[AutoAim] 自动追踪运行异常，已停止: " + e);
            }
            try
            {
                ClearOverride();
            }
            catch
            {
                // 已在 FailTracking 中，避免二次异常。
            }
            ClearTargetState();
        }

        private void EnsureLayerMasks()
        {
            if (_layersFetched) return;
            var layers = GameplayDataSettings.Layers;
            if (layers == null) return;
            _damageReceiverMask = layers.damageReceiverLayerMask;
            _blockBulletMask = layers.blockBulletLayers;
            _layersFetched = true;
        }

        private float GetMaxWorldDistance(ItemAgent_Gun gun)
        {
            float max = _config.maxDistance > 0f
                ? _config.maxDistance
                : (gun != null ? gun.BulletDistance : 0f);
            if (max <= 0f) max = 1000f;
            return max;
        }

        private static Vector3 GetMuzzle(ItemAgent_Gun gun, CharacterMainControl main)
        {
            if (gun != null && gun.muzzle != null) return gun.muzzle.position;
            return main != null ? main.transform.position : Vector3.zero;
        }

        private void RefreshCandidates(CharacterMainControl main, ItemAgent_Gun gun)
        {
            float start = Time.realtimeSinceStartup;

            _candidates.Clear();
            _candidateMap.Clear();
            _currentCandidate = null;

            if (_growOverlapBuffer && _overlapBuffer.Length < MaxOverlapBufferSize)
            {
                int newSize = Mathf.Min(MaxOverlapBufferSize, _overlapBuffer.Length * 2);
                _overlapBuffer = new Collider[newSize];
                _growOverlapBuffer = false;
            }

            if (_damageReceiverMask == 0)
            {
                if (_layersFetched && !_layersWarned)
                {
                    _layersWarned = true;
                    Debug.LogWarning("[AutoAim] 未获取到 damageReceiverLayerMask，无法扫描候选敌人。");
                }
                _lastScanCandidateCount = 0;
                _lastScanMs = 0f;
                return;
            }

            float radius = GetMaxWorldDistance(gun);
            if (radius <= 0f)
            {
                _lastScanCandidateCount = 0;
                _lastScanMs = 0f;
                return;
            }

            Vector3 center = main.transform.position + Vector3.up * 1.0f;
            int hitCount = Physics.OverlapSphereNonAlloc(
                center,
                radius,
                _overlapBuffer,
                _damageReceiverMask,
                QueryTriggerInteraction.Collide);
            if (hitCount >= _overlapBuffer.Length)
            {
                _growOverlapBuffer = true;
            }

            Teams mainTeam = main.Team;
            int candidateCount = 0;
            for (int i = 0; i < hitCount; i++)
            {
                Collider col = _overlapBuffer[i];
                if (col == null) continue;

                CharacterMainControl c = GetCharacterFromCollider(col);
                if (c == null || !IsEligible(c, main, mainTeam)) continue;

                TargetCandidate cand;
                if (!_candidateMap.TryGetValue(c, out cand))
                {
                    if (candidateCount < _candidatePool.Count)
                    {
                        cand = _candidatePool[candidateCount];
                    }
                    else
                    {
                        cand = new TargetCandidate();
                        _candidatePool.Add(cand);
                    }
                    candidateCount++;
                    cand.character = c;
                    cand.colliders.Clear();
                    cand.hasBounds = false;
                    _candidates.Add(cand);
                    _candidateMap.Add(c, cand);
                }
                cand.colliders.Add(col);
            }

            for (int i = candidateCount; i < _candidatePool.Count; i++)
            {
                TargetCandidate unused = _candidatePool[i];
                unused.character = null;
                unused.colliders.Clear();
                unused.hasBounds = false;
            }

            for (int i = 0; i < _candidates.Count; i++)
            {
                TargetCandidate cand = _candidates[i];
                bool has = false;
                Bounds b = default(Bounds);
                for (int j = 0; j < cand.colliders.Count; j++)
                {
                    Collider col = cand.colliders[j];
                    if (col == null || !col.enabled) continue;
                    if (!has)
                    {
                        b = col.bounds;
                        has = true;
                    }
                    else
                    {
                        b.Encapsulate(col.bounds);
                    }
                }

                cand.hasBounds = has;
                cand.bounds = b;
                if (has)
                {
                    cand.coarseCenter = b.center;
                    cand.coarseRadius = b.extents.magnitude;
                }
                else
                {
                    CharacterMainControl c = cand.character;
                    cand.coarseCenter = c != null ? c.transform.position + Vector3.up * 1.0f : center;
                    cand.coarseRadius = 1.0f;
                }
            }

            _lastScanCandidateCount = candidateCount;
            _lastScanMs = (Time.realtimeSinceStartup - start) * 1000f;
            _accumScans++;
            _accumScanMs += _lastScanMs;
        }

        private static CharacterMainControl GetCharacterFromCollider(Collider col)
        {
            if (col == null) return null;
            DamageReceiver receiver = col.GetComponent<DamageReceiver>();
            if (receiver == null)
            {
                receiver = col.GetComponentInParent<DamageReceiver>();
            }
            if (receiver == null)
            {
                receiver = col.GetComponentInChildren<DamageReceiver>();
            }
            if (receiver == null) return null;
            Health health = receiver.health;
            if (health == null) return null;
            return health.TryGetCharacter();
        }

        private static bool IsEligible(CharacterMainControl c, CharacterMainControl main, Teams mainTeam)
        {
            if (c == null || ReferenceEquals(c, main)) return false;
            if (!c.gameObject.activeInHierarchy) return false;
            Health h = c.Health;
            if (h == null || h.IsDead || h.Invincible) return false;
            if (c.Hidden) return false;
            Teams t = c.Team;
            return t != mainTeam && Team.IsEnemy(mainTeam, t);
        }

        private bool FindTarget(
            CharacterMainControl main,
            ItemAgent_Gun gun,
            Camera cam,
            Vector2 aim,
            float radiusPx)
        {
            float maxWorldDist = GetMaxWorldDistance(gun);
            float maxWorldSq = maxWorldDist * maxWorldDist;
            Vector3 muzzle = GetMuzzle(gun, main);
            Teams mainTeam = main.Team;

            TargetCandidate prev = null;
            if (_currentCharacter != null)
            {
                _candidateMap.TryGetValue(_currentCharacter, out prev);
                if (prev != null && !IsEligible(prev.character, main, mainTeam))
                {
                    prev = null;
                }
            }

            float radiusSq = radiusPx * radiusPx;

            TargetOption fastOption;
            if (TryFastPath(main, mainTeam, muzzle, maxWorldDist, maxWorldSq, cam, aim, radiusSq, out fastOption))
            {
                _currentCandidate = fastOption.candidate;
                _currentCharacter = fastOption.candidate.character;
                _targetPoint = fastOption.point;
                _targetScreenPoint = fastOption.screen;
                return true;
            }

            int topCount = 0;
            float stickyRadius = radiusPx * StickyRadiusScale;
            float stickyRadiusSq = stickyRadius * stickyRadius;
            TargetOption prevOption = default(TargetOption);
            bool hasPrev = false;
            if (prev != null
                && IsEligible(prev.character, main, mainTeam)
                && TryGetAimPoint(prev, cam, aim, stickyRadiusSq, _config.aimPart, out Vector3 prevPoint, out Vector3 prevScreen, out float prevDistSq)
                && (prevPoint - muzzle).sqrMagnitude <= maxWorldSq)
            {
                prevOption = new TargetOption
                {
                    candidate = prev,
                    point = prevPoint,
                    screen = prevScreen,
                    distSq = prevDistSq
                };
                hasPrev = true;
            }

            float pixelsPerUnit = ComputePixelsPerUnit(cam);
            for (int i = 0; i < _candidates.Count; i++)
            {
                TargetCandidate cand = _candidates[i];
                if (cand == prev && hasPrev) continue;
                if (!IsEligible(cand.character, main, mainTeam)) continue;
                if (!CoarseInRange(cand, cam, aim, radiusPx, pixelsPerUnit)) continue;
                if (!TryGetAimPoint(cand, cam, aim, radiusSq, _config.aimPart, out Vector3 point, out Vector3 screen, out float distSq)) continue;
                if ((point - muzzle).sqrMagnitude > maxWorldSq) continue;

                InsertTop(ref topCount, new TargetOption
                {
                    candidate = cand,
                    point = point,
                    screen = screen,
                    distSq = distSq
                });
            }

            int optionCount = 0;
            if (hasPrev)
            {
                if (topCount > 0 && _top[0].distSq < prevOption.distSq * StickySwitchRatioSq)
                {
                    _options[optionCount++] = _top[0];
                    _options[optionCount++] = prevOption;
                    for (int i = 1; i < topCount && optionCount < MaxLosChecks; i++)
                    {
                        _options[optionCount++] = _top[i];
                    }
                }
                else
                {
                    _options[optionCount++] = prevOption;
                    for (int i = 0; i < topCount && optionCount < MaxLosChecks; i++)
                    {
                        _options[optionCount++] = _top[i];
                    }
                }
            }
            else
            {
                for (int i = 0; i < topCount && optionCount < MaxLosChecks; i++)
                {
                    _options[optionCount++] = _top[i];
                }
            }

            for (int i = 0; i < optionCount; i++)
            {
                TargetOption opt = _options[i];
                if (!HasLineOfSight(muzzle, main, opt.candidate.character, opt.point))
                {
                    continue;
                }
                _currentCandidate = opt.candidate;
                _currentCharacter = opt.candidate.character;
                _targetPoint = opt.point;
                _targetScreenPoint = opt.screen;
                return true;
            }

            return false;
        }

        private bool TryFastPath(
            CharacterMainControl main,
            Teams mainTeam,
            Vector3 muzzle,
            float maxWorldDist,
            float maxWorldSq,
            Camera cam,
            Vector2 aim,
            float radiusSq,
            out TargetOption option)
        {
            option = default(TargetOption);

            if (_damageReceiverMask == 0) return false;

            Ray ray = cam.ScreenPointToRay(new Vector3(aim.x, aim.y, 0f));
            float rayDistance = maxWorldDist + 25f;
            int hitCount = Physics.RaycastNonAlloc(
                ray,
                _rayHits,
                rayDistance,
                _damageReceiverMask,
                QueryTriggerInteraction.Collide);
            _frameRaycasts++;
            if (hitCount <= 0) return false;

            CharacterMainControl bestChar = null;
            Vector3 bestPoint = default(Vector3);
            float bestRayDist = float.MaxValue;
            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = _rayHits[i];
                Collider col = hit.collider;
                if (col == null) continue;
                if (hit.distance >= bestRayDist) continue;

                CharacterMainControl c = GetCharacterFromCollider(col);
                if (c == null || !IsEligible(c, main, mainTeam)) continue;

                Vector3 p = hit.point;
                if ((p - muzzle).sqrMagnitude > maxWorldSq) continue;

                bestRayDist = hit.distance;
                bestChar = c;
                bestPoint = p;
            }

            if (bestChar == null) return false;

            TargetCandidate cand;
            if (!_candidateMap.TryGetValue(bestChar, out cand))
            {
                _scanTimer = 0f;
                return false;
            }

            Vector3 point;
            Vector3 screen;
            float distSq;
            if (_config.aimPart == 0)
            {
                point = bestPoint;
                _frameProjections++;
                screen = cam.WorldToScreenPoint(point);
                if (screen.z <= 0f) return false;
                float dx = screen.x - aim.x;
                float dy = screen.y - aim.y;
                distSq = dx * dx + dy * dy;
                if (distSq > radiusSq) return false;
            }
            else
            {
                if (!TryGetAimPoint(cand, cam, aim, radiusSq, _config.aimPart, out point, out screen, out distSq))
                {
                    return false;
                }
            }

            if (!HasLineOfSight(muzzle, main, bestChar, point)) return false;

            option = new TargetOption
            {
                candidate = cand,
                point = point,
                screen = screen,
                distSq = distSq
            };
            return true;
        }

        private bool CoarseInRange(
            TargetCandidate cand,
            Camera cam,
            Vector2 aim,
            float radiusPx,
            float pixelsPerUnit)
        {
            Vector3 screen = cam.WorldToScreenPoint(cand.coarseCenter);
            _frameProjections++;
            if (screen.z <= 0f) return false;

            float radius = Mathf.Max(cand.coarseRadius, 0.3f) + 0.2f;
            float margin = radius * pixelsPerUnit / Mathf.Max(screen.z, 0.1f) + 2f;
            float limit = radiusPx + margin;
            float dx = screen.x - aim.x;
            float dy = screen.y - aim.y;
            return dx * dx + dy * dy <= limit * limit;
        }

        private static float ComputePixelsPerUnit(Camera cam)
        {
            if (cam.orthographic)
            {
                return Screen.height / Mathf.Max(0.01f, cam.orthographicSize * 2f);
            }
            float fov = cam.fieldOfView;
            if (fov <= 1f || fov >= 179f) fov = 60f;
            return Screen.height / (2f * Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad));
        }

        private void InsertTop(ref int topCount, TargetOption option)
        {
            int insertAt;
            if (topCount < MaxTopCandidates)
            {
                insertAt = topCount;
                topCount++;
            }
            else
            {
                if (option.distSq >= _top[MaxTopCandidates - 1].distSq) return;
                insertAt = MaxTopCandidates - 1;
            }

            while (insertAt > 0 && option.distSq < _top[insertAt - 1].distSq)
            {
                _top[insertAt] = _top[insertAt - 1];
                insertAt--;
            }
            _top[insertAt] = option;
        }

        private bool TryGetAimPoint(
            TargetCandidate cand,
            Camera cam,
            Vector2 aim,
            float radiusSq,
            int aimPart,
            out Vector3 point,
            out Vector3 screen,
            out float distSq)
        {
            point = default(Vector3);
            screen = default(Vector3);
            distSq = float.MaxValue;

            CharacterMainControl c = cand.character;
            if (c == null) return false;

            Vector3 bodyCenter = c.transform.position + Vector3.up * 1.0f;

            if (aimPart == 1)
            {
                CharacterModel model = c.characterModel;
                Transform socket = model != null ? model.HelmatSocket : null;
                Vector3 socketPos = socket != null ? socket.position : bodyCenter + Vector3.up * 0.55f;
                point = socketPos;
                float best = 2.25f;
                for (int i = 0; i < cand.colliders.Count; i++)
                {
                    Collider col = cand.colliders[i];
                    if (col == null || !col.enabled) continue;
                    Vector3 center = col.bounds.center;
                    float d = (center - socketPos).sqrMagnitude;
                    if (d < best)
                    {
                        best = d;
                        point = center;
                    }
                }
                return Project(point, cam, aim, radiusSq, out screen, out distSq);
            }

            if (aimPart == 2)
            {
                bool found = false;
                float best = float.MaxValue;
                for (int i = 0; i < cand.colliders.Count; i++)
                {
                    Collider col = cand.colliders[i];
                    if (col == null || !col.enabled) continue;
                    Vector3 center = col.bounds.center;
                    float d = (center - bodyCenter).sqrMagnitude;
                    if (d < best)
                    {
                        best = d;
                        point = center;
                        found = true;
                    }
                }
                if (!found) point = bodyCenter;
                return Project(point, cam, aim, radiusSq, out screen, out distSq);
            }

            bool any = false;
            float bestDist = float.MaxValue;
            for (int i = 0; i < cand.colliders.Count; i++)
            {
                Collider col = cand.colliders[i];
                if (col == null || !col.enabled) continue;
                Vector3 center = col.bounds.center;
                if (!Project(center, cam, aim, radiusSq, out Vector3 s, out float d)) continue;
                if (d < bestDist)
                {
                    bestDist = d;
                    point = center;
                    screen = s;
                    any = true;
                }
            }
            if (any)
            {
                distSq = bestDist;
                return true;
            }

            point = bodyCenter;
            return Project(point, cam, aim, radiusSq, out screen, out distSq);
        }

        private bool Project(
            Vector3 world,
            Camera cam,
            Vector2 aim,
            float radiusSq,
            out Vector3 screen,
            out float distSq)
        {
            _frameProjections++;
            screen = cam.WorldToScreenPoint(world);
            distSq = float.MaxValue;
            if (screen.z <= 0f) return false;
            float dx = screen.x - aim.x;
            float dy = screen.y - aim.y;
            distSq = dx * dx + dy * dy;
            return distSq <= radiusSq;
        }

        private bool HasLineOfSight(
            Vector3 muzzle,
            CharacterMainControl main,
            CharacterMainControl target,
            Vector3 point)
        {
            if (!_layersFetched) return true;
            Vector3 delta = point - muzzle;
            if (delta.sqrMagnitude < 0.0001f) return false;

            _frameLinecasts++;
            if (!Physics.Linecast(muzzle, point, out RaycastHit hit, _blockBulletMask, QueryTriggerInteraction.Ignore))
            {
                return true;
            }

            if (IsMuzzleOwnHit(muzzle, point, hit.collider, target))
            {
                return true;
            }
            return IsTargetCollider(hit.collider, target);
        }

        private bool IsMuzzleOwnHit(
            Vector3 muzzle,
            Vector3 point,
            Collider hitCollider,
            CharacterMainControl target)
        {
            Vector3 start = Vector3.MoveTowards(muzzle, point, 0.75f);
            _frameLinecasts++;
            if (Physics.Linecast(start, point, out RaycastHit second, _blockBulletMask, QueryTriggerInteraction.Ignore))
            {
                return IsTargetCollider(second.collider, target);
            }
            return true;
        }

        private static bool IsTargetCollider(Collider col, CharacterMainControl target)
        {
            return col != null && target != null && col.transform.IsChildOf(target.transform);
        }

        private Vector3 ApplyLead(
            CharacterMainControl main,
            ItemAgent_Gun gun,
            TargetCandidate cand,
            Vector3 point)
        {
            if (!_config.leadTargets || cand == null || cand.character == null) return point;

            Vector3 velocity = cand.character.Velocity;
            if (velocity.sqrMagnitude < 0.01f) return point;

            float speed = gun.BulletSpeed * main.GunBulletSpeedMultiplier;
            if (speed <= 0.01f) return point;

            Vector3 muzzle = GetMuzzle(gun, main);
            float dist = Vector3.Distance(muzzle, point);
            float travel = dist / speed;
            Vector3 lead = velocity * travel;

            float maxLead = Mathf.Min(8f, dist * 0.5f);
            float leadSq = lead.sqrMagnitude;
            if (leadSq > maxLead * maxLead && leadSq > 0.0001f)
            {
                lead *= maxLead / Mathf.Sqrt(leadSq);
            }
            return point + lead;
        }

        private bool ApplyOverride(ItemAgent_Gun gun, Vector3 point)
        {
            if (OverrideField == null || gun == null) return false;
            gun.OverrideShootPoint(point);
            return true;
        }

        private void ClearOverride()
        {
            ItemAgent_Gun gun = _trackedGun;
            if (gun == null) return;
            if (OverrideField == null)
            {
                if (!_overrideFieldWarned)
                {
                    _overrideFieldWarned = true;
                    Debug.LogWarning("[AutoAim] 未找到 ItemAgent_Gun.overrideShootPoint 字段，无法清理覆盖瞄准点。");
                }
                return;
            }
            try
            {
                OverrideField.SetValue(gun, false);
            }
            catch (Exception e)
            {
                if (!_overrideFieldWarned)
                {
                    _overrideFieldWarned = true;
                    Debug.LogWarning("[AutoAim] 清理 overrideShootPoint 失败: " + e.Message);
                }
            }
        }

        private void ClearCandidates()
        {
            _candidates.Clear();
            _candidateMap.Clear();
            _currentCandidate = null;
        }

        private void ClearTargetState()
        {
            _hasTarget = false;
            _currentCandidate = null;
            _currentCharacter = null;
        }

        private void UpdateHudState()
        {
            if (_hud == null) return;
            bool show = _panelOpen;
            if (!show && _config.enabled && !_faulted)
            {
                if (_config.showRangeCircle || _config.showDebugStats)
                {
                    show = true;
                }
                else if (_hasTarget && (_config.showTargetMarker || _config.showDebugLine))
                {
                    show = true;
                }
            }
            _hud.enabled = show;
        }

        private void AccumulateStats()
        {
            if (!_config.showDebugStats)
            {
                ResetStatsAccumulators();
                return;
            }

            _accumFrames++;
            _accumProjections += _frameProjections;
            _accumRaycasts += _frameRaycasts;
            _accumLinecasts += _frameLinecasts;
            _statsTimer += Time.unscaledDeltaTime;
            if (_statsTimer < StatsInterval) return;

            float frames = Mathf.Max(1, _accumFrames);
            float scansPerSec = _statsTimer > 0f ? _accumScans / _statsTimer : 0f;
            float avgScanMs = _accumScans > 0 ? _accumScanMs / _accumScans : 0f;
            _statsText = string.Format(
                "候选: {0} (上次扫描) | 扫描: {1:0.0}/s, {2:0.00} ms\n每帧: 投影 {3:0.0} | 射线 {4:0.0} | LOS {5:0.0}",
                _lastScanCandidateCount,
                scansPerSec,
                avgScanMs,
                _accumProjections / frames,
                _accumRaycasts / frames,
                _accumLinecasts / frames);
            ResetStatsAccumulators();
        }

        private void ResetStatsAccumulators()
        {
            _accumFrames = 0;
            _accumScans = 0;
            _accumProjections = 0f;
            _accumRaycasts = 0f;
            _accumLinecasts = 0f;
            _accumScanMs = 0f;
            _statsTimer = 0f;
        }

        private void MarkDirty()
        {
            _dirty = true;
            _saveTimer = 0.35f;
        }

        private void LoadConfig()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    string json = File.ReadAllText(_configPath);
                    AutoAimConfig loaded = JsonUtility.FromJson<AutoAimConfig>(json);
                    if (loaded != null) _config = loaded;
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AutoAim] 读取配置失败，使用默认值: " + e.Message);
                _config = new AutoAimConfig();
            }
            _config.Clamp();
        }

        private void SaveConfig()
        {
            try
            {
                File.WriteAllText(_configPath, JsonUtility.ToJson(_config, true));
            }
            catch (Exception e)
            {
                Debug.LogWarning("[AutoAim] 保存配置失败: " + e.Message);
            }
        }

        private void ResetConfig()
        {
            AutoAimConfig defaults = new AutoAimConfig();
            defaults.Clamp();
            _config = defaults;
            _rebindTarget = BindTarget.None;
            MarkDirty();
        }

        private void BuildGuiAssets()
        {
            _circleTex = CreateCircleTexture(256, 3f);
            _lineTex = CreateLineTexture();
            _ringIcon = CreateRingTexture(64, 5f);
            _font = Font.CreateDynamicFontFromOSFont(
                new[] { "Microsoft YaHei", "SimHei", "Arial Unicode MS", "Arial" },
                16);
        }

        private static Texture2D CreateCircleTexture(int size, float thickness)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            Color[] pixels = new Color[size * size];
            float half = size * 0.5f;
            float outer = half - 1f;
            float inner = outer - thickness;
            for (int y = 0; y < size; y++)
            {
                float dy = y - half + 0.5f;
                for (int x = 0; x < size; x++)
                {
                    float dx = x - half + 0.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(outer - d + 0.5f) * Mathf.Clamp01(d - inner + 0.5f);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private static Texture2D CreateLineTexture()
        {
            Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.SetPixel(0, 0, Color.white);
            tex.Apply();
            return tex;
        }

        private static Texture2D CreateRingTexture(int size, float thickness)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.hideFlags = HideFlags.HideAndDontSave;
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            Color[] pixels = new Color[size * size];
            float half = size * 0.5f;
            float outer = half - 1f;
            float inner = outer - thickness;
            for (int y = 0; y < size; y++)
            {
                float dy = y - half + 0.5f;
                for (int x = 0; x < size; x++)
                {
                    float dx = x - half + 0.5f;
                    float d = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.Clamp01(outer - d + 0.5f) * Mathf.Clamp01(d - inner + 0.5f);
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        private void EnsureStyles()
        {
            if (_windowStyle != null && _windowStyle.fontSize >= 15) return;

            _windowStyle = new GUIStyle(GUI.skin.window);
            _windowStyle.font = _font;
            _windowStyle.fontSize = 16;
            _windowStyle.padding = new RectOffset(12, 12, 28, 12);
            _windowStyle.normal.textColor = Color.white;

            _labelStyle = new GUIStyle(GUI.skin.label);
            _labelStyle.font = _font;
            _labelStyle.fontSize = 15;
            _labelStyle.normal.textColor = new Color(0.95f, 0.95f, 0.95f, 1f);
            _labelStyle.wordWrap = true;

            _valueStyle = new GUIStyle(GUI.skin.label);
            _valueStyle.font = _font;
            _valueStyle.fontSize = 14;
            _valueStyle.normal.textColor = new Color(0.9f, 0.9f, 0.9f, 1f);
            _valueStyle.wordWrap = true;

            _wrapStyle = new GUIStyle(GUI.skin.label);
            _wrapStyle.font = _font;
            _wrapStyle.fontSize = 13;
            _wrapStyle.normal.textColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            _wrapStyle.wordWrap = true;

            _buttonStyle = new GUIStyle(GUI.skin.button);
            _buttonStyle.font = _font;
            _buttonStyle.fontSize = 14;
            _buttonStyle.normal.textColor = Color.white;

            _toggleStyle = new GUIStyle(GUI.skin.toggle);
            _toggleStyle.font = _font;
            _toggleStyle.fontSize = 15;
            _toggleStyle.normal.textColor = Color.white;
            _toggleStyle.onNormal.textColor = Color.white;
        }

        internal void DrawHudGui()
        {
            EnsureStyles();

            if (Event.current.type == EventType.Repaint)
            {
                if (_panelOpen)
                {
                    GUI.color = new Color(0f, 0f, 0f, 0.45f);
                    GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), _lineTex);
                    GUI.color = Color.white;
                }

                if (_config.showRangeCircle && (_panelOpen || (_config.enabled && !_faulted)))
                {
                    DrawCircle(_aimScreen, Mathf.Max(4f, Screen.height * (_config.rangePercent * 0.01f)));
                }

                if (_config.enabled && !_faulted && _hasTarget)
                {
                    if (_config.showTargetMarker)
                    {
                        DrawMarker(_targetScreenPoint);
                    }
                    if (_config.showDebugLine && _debugCamera != null)
                    {
                        DrawDebugLine(_debugCamera);
                    }
                }
            }

            if (_panelOpen)
            {
                _panelRect.x = Mathf.Clamp(_panelRect.x, 0f, Mathf.Max(0f, Screen.width - _panelRect.width));
                _panelRect.y = Mathf.Clamp(_panelRect.y, 0f, Mathf.Max(0f, Screen.height - _panelRect.height));
                _panelRect = GUI.Window(WindowId, _panelRect, DrawSettingsWindow, "子弹自动追踪 设置", _windowStyle);
            }
            else if (_config.enabled && !_faulted && _config.showDebugStats && !string.IsNullOrEmpty(_statsText))
            {
                GUI.Label(new Rect(12f, 12f, 460f, 120f), _statsText, _valueStyle);
            }
        }

        private void DrawSettingsWindow(int id)
        {
            GUILayout.Space(4f);
            GUILayout.BeginScrollView(Vector2.zero, GUILayout.ExpandHeight(true));

            ToggleOption("启用自动追踪（开火时生效）", ref _config.enabled);

            GUILayout.Space(6f);
            GUILayout.Label("追踪范围（鼠标为中心的屏幕半径）: " + _config.rangePercent.ToString("0.0") + "%", _labelStyle);
            float newRange = GUILayout.HorizontalSlider(_config.rangePercent, 0.5f, 30f);
            if (Mathf.Abs(newRange - _config.rangePercent) > 0.001f)
            {
                _config.rangePercent = newRange;
                MarkDirty();
            }

            GUILayout.Label("最大追踪距离: " + _config.maxDistance.ToString("0") + " m（0 = 使用当前武器射程）", _labelStyle);
            float newDistance = GUILayout.HorizontalSlider(_config.maxDistance, 0f, 500f);
            if (Mathf.Abs(newDistance - _config.maxDistance) > 0.001f)
            {
                _config.maxDistance = newDistance;
                MarkDirty();
            }

            GUILayout.Space(6f);
            bool newAds = GUILayout.Toggle(_config.adsOnly, "仅在开镜 / ADS 时生效", _toggleStyle);
            if (newAds != _config.adsOnly)
            {
                _config.adsOnly = newAds;
                MarkDirty();
            }

            GUILayout.Space(4f);
            GUILayout.Label("瞄准部位", _labelStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("自动", _buttonStyle))
            {
                _config.aimPart = 0;
                MarkDirty();
            }
            if (GUILayout.Button("头部", _buttonStyle))
            {
                _config.aimPart = 1;
                MarkDirty();
            }
            if (GUILayout.Button("躯干", _buttonStyle))
            {
                _config.aimPart = 2;
                MarkDirty();
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            bool newLead = GUILayout.Toggle(_config.leadTargets, "移动目标提前量预判", _toggleStyle);
            if (newLead != _config.leadTargets)
            {
                _config.leadTargets = newLead;
                MarkDirty();
            }

            GUILayout.Space(6f);
            GUILayout.Label("显示", _labelStyle);
            ToggleOption("显示范围圈", ref _config.showRangeCircle);
            ToggleOption("显示目标标记", ref _config.showTargetMarker);
            ToggleOption("显示调试连线", ref _config.showDebugLine);
            ToggleOption("显示性能统计", ref _config.showDebugStats);

            GUILayout.Space(6f);
            GUILayout.Label("热键（点击后按新按键，Esc 取消）", _labelStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(_rebindTarget == BindTarget.Panel ? "请按新按键..." : "面板: " + KeyName(_config.panelKey), _buttonStyle))
            {
                _rebindTarget = BindTarget.Panel;
            }
            if (GUILayout.Button(_rebindTarget == BindTarget.Toggle ? "请按新按键..." : "开关追踪: " + KeyName(_config.toggleKey), _buttonStyle))
            {
                _rebindTarget = BindTarget.Toggle;
            }
            GUILayout.EndHorizontal();
            if (_rebindTarget != BindTarget.None)
            {
                GUILayout.Label("等待按键输入（Esc 取消）...", _valueStyle);
            }

            if (_config.showDebugStats && !string.IsNullOrEmpty(_statsText))
            {
                GUILayout.Space(4f);
                GUILayout.Label(_statsText, _wrapStyle);
            }

            GUILayout.Space(8f);
            if (GUILayout.Button("恢复默认设置", _buttonStyle))
            {
                ResetConfig();
            }
            if (GUILayout.Button("关闭设置（Esc）", _buttonStyle))
            {
                ClosePanel();
            }

            GUILayout.Space(8f);
            GUILayout.Label("配置文件: " + _configPath, _wrapStyle);
            GUILayout.Label("追踪时子弹方向会沿“枪口→目标”计算，但枪械原有散射仍会叠加，不保证 100% 命中。", _wrapStyle);

            GUILayout.EndScrollView();
            GUI.DragWindow(new Rect(0f, 0f, _panelRect.width, 24f));
        }

        private void ToggleOption(string label, ref bool value)
        {
            bool next = GUILayout.Toggle(value, label, _toggleStyle);
            if (next != value)
            {
                value = next;
                MarkDirty();
            }
        }

        private static string KeyName(int keyCode)
        {
            return ((KeyCode)keyCode).ToString();
        }

        private void DrawCircle(Vector2 center, float radiusPx)
        {
            float size = Mathf.Max(4f, radiusPx * 2f);
            // center 使用 Unity 屏幕坐标（左下角原点），GUI.DrawTexture 使用左上角原点
            float guiCenterX = center.x;
            float guiCenterY = Screen.height - center.y;
            GUI.color = new Color(0.25f, 0.9f, 1f, 0.85f);
            GUI.DrawTexture(new Rect(guiCenterX - size * 0.5f, guiCenterY - size * 0.5f, size, size), _circleTex);
            GUI.color = Color.white;
        }

        private void DrawMarker(Vector3 screenPoint)
        {
            if (screenPoint.z <= 0f) return;
            float size = 18f;
            float x = screenPoint.x - size * 0.5f;
            float y = Screen.height - screenPoint.y - size * 0.5f;
            GUI.color = new Color(1f, 0.32f, 0.28f, 0.95f);
            GUI.DrawTexture(new Rect(x, y, size, size), _ringIcon);
            GUI.color = Color.white;
        }

        private void DrawDebugLine(Camera cam)
        {
            Vector3 a = cam.WorldToScreenPoint(_debugStartWorld);
            Vector3 b = cam.WorldToScreenPoint(_debugEndWorld);
            if (a.z <= 0f || b.z <= 0f) return;

            Vector2 p1 = new Vector2(a.x, Screen.height - a.y);
            Vector2 p2 = new Vector2(b.x, Screen.height - b.y);
            Vector2 delta = p2 - p1;
            float length = delta.magnitude;
            if (length < 0.5f) return;

            float angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            Matrix4x4 matrix = GUI.matrix;
            GUIUtility.RotateAroundPivot(angle, p1);
            GUI.color = new Color(1f, 0.95f, 0.25f, 0.9f);
            GUI.DrawTexture(new Rect(p1.x, p1.y - 1f, length, 2f), _lineTex);
            GUI.color = Color.white;
            GUI.matrix = matrix;
        }

        private static KeyCode[] BuildBindableKeys()
        {
            Array values = Enum.GetValues(typeof(KeyCode));
            List<KeyCode> list = new List<KeyCode>(values.Length);
            for (int i = 0; i < values.Length; i++)
            {
                KeyCode key = (KeyCode)values.GetValue(i);
                if (AutoAimConfig.IsBindableKey((int)key))
                {
                    list.Add(key);
                }
            }
            return list.ToArray();
        }
    }
}
