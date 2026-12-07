using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public partial class TroopLabelManager
{
    [Header("Oyuncu Savaş Gösterimi")]
    [Min(.05f)] public float battleCameraDuration = .55f;
    [Min(.05f)] public float battleApproachDuration = .4f;
    [Min(.1f)] public float battleClashDuration = 1.05f;
    [Min(.05f)] public float battleDefeatDuration = .4f;
    [Min(.05f)] public float battleEntryDuration = .5f;
    // Retain serialized data from earlier scenes; battle focus now preserves zoom.
    [HideInInspector] public float battleCameraZoomFactor = .16f;

    bool battleReplayActive;
    bool battleBackgroundCameraValid;
    Vector3 battleBackgroundCameraPosition;
    Quaternion battleBackgroundCameraRotation;
    float battleBackgroundZoom;
    float battleBackgroundAspect;
    int battleBackgroundPixelHeight;
    readonly Dictionary<GameObject, bool> battleOriginalVisibility = new Dictionary<GameObject, bool>();
    GameObject battleRoot;
    Material battleMaterial;
    public bool CanPlayBattlePresentation => _initialized && isActiveAndEnabled && cam != null &&
        mapQuad != null && _unitSprites[0] != null && MapManager.Instance != null &&
        MapManager.Instance.IsMapMovementEnabled;

    sealed class BattleUnit
    {
        public Transform root, art;
        public SpriteRenderer renderer;
        public Text count;
        public LabelRefs label;
        public float size;
        public float side;
        public int tier, direction;
        public bool ship, transport;
        public Vector3 rest;
        public Vector3? initialPosition;
        public int displayedCount = -1;
        public float nextCountUpdate;
    }

    public void BeginBattleReplay()
    {
        if (battleReplayActive) return;
        battleReplayActive = true;
        battleBackgroundCameraValid = false;
        _unitPulses.Clear();
        MapManager.Instance?.ClearSelectionTint();
    }

    public void EndBattleReplay()
    {
        RestoreBattleParticipants();
        if (battleRoot != null) Destroy(battleRoot);
        battleRoot = null;
        if (!battleReplayActive) return;
        battleReplayActive = false;
        _nextVisibilityRefreshTime = 0f;
        _fullRefreshPending = true;
    }

    void RestoreBattleParticipants()
    {
        foreach (var entry in battleOriginalVisibility)
            if (entry.Key != null) entry.Key.SetActive(entry.Value);
        battleOriginalVisibility.Clear();
    }

    void UpdateBattleBackgroundLabels()
    {
        if (cam == null) return;
        Vector3 position = cam.transform.position;
        Quaternion rotation = cam.transform.rotation;
        float zoom = cam.orthographicSize;
        float aspect = cam.aspect;
        int pixelHeight = cam.pixelHeight;
        if (battleBackgroundCameraValid && position == battleBackgroundCameraPosition &&
            rotation == battleBackgroundCameraRotation && zoom == battleBackgroundZoom &&
            aspect == battleBackgroundAspect && pixelHeight == battleBackgroundPixelHeight) return;
        battleBackgroundCameraValid = true;
        battleBackgroundCameraPosition = position;
        battleBackgroundCameraRotation = rotation;
        battleBackgroundZoom = zoom;
        battleBackgroundAspect = aspect;
        battleBackgroundPixelHeight = pixelHeight;
        // Freeze troop counts during replay, but follow camera panning and map wrapping.
        foreach (var entry in _labels)
        {
            if (entry.Value.root == null || !entry.Value.root.activeSelf) continue;
            ApplyScale(entry.Value);
            LayoutUnitIcon(entry.Value);
            PositionSeaLabel(entry.Key, entry.Value.root);
        }
    }

    public IEnumerator PlayBattlePresentation(ArmyManager.CombatReport report, Func<bool> skip)
    {
        if (!CanPlayBattlePresentation || report == null || skip == null || skip()) yield break;
        Func<bool> stop = () => skip() || !CanPlayBattlePresentation;
        var map = MapManager.Instance;
        Vector3? toCenter = map.GetProvinceWorldCenter(report.toId);
        Vector3? fromCenter = map.GetProvinceWorldCenter(report.fromId);
        if (!toCenter.HasValue || !fromCenter.HasValue) yield break;
        Vector3 to = toCenter.Value;
        Vector3 from = map.GetWorldPositionNear(fromCenter.Value, to);
        if (report.hasPresentationState)
            SetBattleProvinceTroops(report.toId, report.defenderTag, report.defenderTier, report.defenderInitial, report.defenderExperience);
        bool firingFromSea = map.GetProvince(report.fromId)?.IsSea == true && !report.attackerIsTransport;
        bool stationaryFire = firingFromSea || report.attackerStayedAtSource;
        yield return map.FocusBattleCamera(report.toId, battleCameraDuration, stop, stationaryFire ? report.fromId : null);
        if (stop()) yield break;
        // Resolve the nearest wrapped copy again after the camera has moved.
        to = map.GetProvinceWorldCenter(report.toId).Value;
        from = map.GetWorldPositionNear(map.GetProvinceWorldCenter(report.fromId).Value, to);
        Vector3 heading = to - from;
        if (heading.sqrMagnitude < .000001f) heading = mapQuad.transform.right;
        heading.Normalize();
        float labelScale = LabelWorldScale;
        bool attackerShip = map.GetProvince(report.fromId)?.IsSea == true;
        bool landing = report.combatType == ArmyManager.CombatReportType.NavalLanding &&
            NavalRules.CanDisembark(report.attackerTier, report.attackerIsTransport);
        bool defenderShip = map.GetProvince(report.toId)?.IsSea == true;
        float size = Mathf.Max(GetUnitIconPixelSize(attackerShip), GetUnitIconPixelSize(defenderShip)) * LabelWorldUnitsPerPixel;
        // Keep both forces in the attack camera even when provinces are far apart.
        Vector3 staging = to - heading * Mathf.Min(Vector3.Distance(from, to), cam.orthographicSize * .65f);
        Vector3 attackerContact = to - heading * size * .42f;
        Vector3 defenderContact = to + heading * size * .42f;
        Quaternion facing = cam.transform.rotation;
        Vector3 localHeading = Quaternion.Inverse(facing) * heading;
        int direction = DirectionForUnit(localHeading);

        if (battleMaterial == null)
        {
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null) yield break;
            battleMaterial = new Material(shader);
        }
        battleRoot = new GameObject("PlayerBattle_Runtime");
        Canvas canvas = battleRoot.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.worldCamera = cam;
        canvas.sortingOrder = _worldCanvas != null ? _worldCanvas.sortingOrder : 50;
        if (_worldCanvas != null) canvas.referencePixelsPerUnit = _worldCanvas.referencePixelsPerUnit;
        try
        {
            BattleUnit attacker = CreateBattleUnit("Attacker", report.attackerTier, attackerShip, direction,
                report.attackerSent, report.attackerTag, report.fromId, labelScale, facing, report.attackerExperience, report.attackerIsTransport);
            BattleUnit defender = report.defenderInitial > 0
                ? CreateBattleUnit("Defender", report.defenderTier, defenderShip, (direction + 4) % 8,
                    report.defenderInitial, report.defenderTag, report.toId, labelScale, facing, report.defenderExperience, report.defenderIsTransport) : null;
            if (attacker == null || (report.defenderInitial > 0 && defender == null)) yield break;
            staging = attacker.initialPosition ?? from;
            SetBattlePosition(attacker, staging);
            Vector3 defenderStart = defender?.initialPosition ?? to;
            SetBattlePosition(defender, defenderStart);
            if (stationaryFire)
            {
                // Both forces fire from their own province. Only a victorious sea
                // assault advances afterwards; bombardment never moves onto land.
                attackerContact = staging + heading * size * .12f;
                defenderContact = defenderStart;
            }
            // The midpoint separates the sea approach from the landing advance.
            Vector3 shore = Vector3.Lerp(from, to, .5f);
            if (landing)
            {
                SoundEffectManager.Play(SoundEffectManager.Effect.ShipMove);
                yield return BattlePhase(battleApproachDuration * .5f, stop, t => {
                    SetBattlePosition(attacker, Vector3.Lerp(staging, shore, SmoothBattle(t)));
                    SetBattlePose(attacker, t * battleApproachDuration * .5f, LandUnitMotion.Walk);
                });
                SoundEffectManager.Stop(SoundEffectManager.Effect.ShipMove);
                if (stop()) yield break;
                SetBattleUnitForm(attacker, false, report.attackerTag, direction);
                SetBattlePosition(attacker, shore);
            }
            Vector3 advanceStart = landing ? shore : staging;
            SoundEffectManager.Effect advanceMoveEffect = attackerShip && !landing
                ? SoundEffectManager.Effect.ShipMove
                : SoundEffectManager.Effect.LandArmyMove;
            SoundEffectManager.Play(advanceMoveEffect);
            yield return BattlePhase(landing ? battleApproachDuration * .5f : battleApproachDuration, stop, t => {
                SetBattlePosition(attacker, Vector3.Lerp(advanceStart, attackerContact, SmoothBattle(t)));
                SetBattlePosition(defender, Vector3.Lerp(defenderStart, defenderContact, SmoothBattle(t)));
                SetBattlePose(attacker, t * battleApproachDuration, LandUnitMotion.Walk);
            });
            SoundEffectManager.Stop(advanceMoveEffect);
            if (stop()) yield break;
            if (defender != null)
            {
                if (attacker.ship && !attacker.transport) attacker.direction = CombatFacingDirection(localHeading, true);
                if (defender.ship && !defender.transport) defender.direction = CombatFacingDirection(-localHeading, true);
                SoundEffectManager.Play(attacker.ship && !landing ? SoundEffectManager.Effect.ShipAttack : SoundEffectManager.Effect.AttackingSoldier);
                if (defender.ship && !report.defenderIsTransport)
                    SoundEffectManager.Play(SoundEffectManager.Effect.DefendingShipCannon);
                else if (!defender.ship)
                    SoundEffectManager.Play(SoundEffectManager.Effect.DefendingSoldier);
                yield return BattlePhase(battleClashDuration, stop, t => {
                    float clock = t * Mathf.PI * 6f;
                    SetBattlePose(attacker, t * (UnitAnimations(attacker.ship, attacker.transport)?.Duration(attacker.tier, LandUnitMotion.Attack) ?? 1f), LandUnitMotion.Attack);
                    SetBattlePose(defender, t * (UnitAnimations(defender.ship, defender.transport)?.Duration(defender.tier, LandUnitMotion.Defend) ?? 1f),
                        report.defenderIsTransport ? LandUnitMotion.Idle : LandUnitMotion.Defend);
                    float hit = Mathf.Max(0, Mathf.Sin(clock));
                    attacker.renderer.color = report.attackerLosses > 0 && hit > .83f ? new Color(1f,.48f,.38f) : Color.white;
                    defender.renderer.color = report.defenderLosses > 0 && hit < .1f ? new Color(1f,.48f,.38f) : Color.white;
                    SetBattleCount(attacker, Mathf.RoundToInt(Mathf.Lerp(report.attackerSent, report.attackerSurvivors, t)), t >= 1f);
                    SetBattleCount(defender, Mathf.RoundToInt(Mathf.Lerp(report.defenderInitial, report.defenderSurvivors, t)), t >= 1f);
                });
                if (stop()) yield break;
                BattleUnit defeated = report.attackerWon ? defender : attacker;
                BattleUnit winner = report.attackerWon ? attacker : defender;
                SetBattlePose(winner, 0, LandUnitMotion.Idle);
                winner.renderer.color = Color.white;
                yield return BattlePhase(battleDefeatDuration, stop, t => {
                    SetBattlePose(defeated, t * battleDefeatDuration, LandUnitMotion.Defend);
                    defeated.renderer.color = Color.white;
                });
            }
            if (stop()) yield break;
            // Occupation appears after the defender's defeat, never before the clash.
            if (report.attackerWon && !report.attackerStayedAtSource)
            {
                attacker.direction = direction;
                SoundEffectManager.Effect entryMoveEffect = attacker.ship
                    ? SoundEffectManager.Effect.ShipMove
                    : SoundEffectManager.Effect.LandArmyMove;
                SoundEffectManager.Play(entryMoveEffect);
                yield return BattlePhase(battleEntryDuration, stop, t => {
                    SetBattlePosition(attacker, Vector3.Lerp(attackerContact, to, SmoothBattle(t)));
                    SetBattlePose(attacker, t * battleEntryDuration, LandUnitMotion.Walk);
                });
                SoundEffectManager.Stop(entryMoveEffect);
            }
            else if (report.attackerSurvivors > 0)
            {
                attacker.direction = (direction + 4) % 8;
                // A retreating force survives in gameplay; show it withdrawing.
                attacker.renderer.color = Color.white;
                attacker.art.localScale = Vector3.one * attacker.size;
                if (attacker.count != null) attacker.count.color = textColor;
                SoundEffectManager.Effect retreatMoveEffect = attacker.ship
                    ? SoundEffectManager.Effect.ShipMove
                    : SoundEffectManager.Effect.LandArmyMove;
                SoundEffectManager.Play(retreatMoveEffect);
                yield return BattlePhase(battleEntryDuration, stop, t => {
                    SetBattlePosition(attacker, Vector3.Lerp(attackerContact, landing ? shore : staging, SmoothBattle(t)));
                    SetBattlePose(attacker, t * battleEntryDuration, LandUnitMotion.Walk);
                });
                SoundEffectManager.Stop(retreatMoveEffect);
                if (landing && !stop())
                {
                    SetBattleUnitForm(attacker, true, report.attackerTag, (direction + 4) % 8);
                    SetBattlePosition(attacker, shore);
                    SoundEffectManager.Play(SoundEffectManager.Effect.ShipMove);
                    yield return BattlePhase(battleEntryDuration * .5f, stop, t => {
                        SetBattlePosition(attacker, Vector3.Lerp(shore, staging, SmoothBattle(t)));
                        SetBattlePose(attacker, t * battleEntryDuration * .5f, LandUnitMotion.Walk);
                    });
                    SoundEffectManager.Stop(SoundEffectManager.Effect.ShipMove);
                }
            }
            if (!stop())
            {
                CountryManager.Instance?.PresentBattleOccupation(report);
                ApplyBattleTroopSnapshot(report);
            }
        }
        finally
        {
            SoundEffectManager.Stop(SoundEffectManager.Effect.LandArmyMove);
            SoundEffectManager.Stop(SoundEffectManager.Effect.ShipMove);
            RestoreBattleParticipants();
            if (battleRoot != null) battleRoot.SetActive(false);
            if (battleRoot != null) Destroy(battleRoot);
            battleRoot = null;
        }
    }

    IEnumerator BattlePhase(float duration, Func<bool> skip, Action<float> pose)
    {
        float elapsed = 0;
        duration = Mathf.Max(.01f, duration);
        while (elapsed < duration && !skip() && CanPlayBattlePresentation)
        {
            pose(Mathf.Clamp01(elapsed / duration));
            elapsed += Time.unscaledDeltaTime;
            yield return null;
        }
        if (!skip() && CanPlayBattlePresentation) pose(1f);
    }

    static float SmoothBattle(float t) => t * t * (3f - 2f * t);

    BattleUnit CreateBattleUnit(string name, int tier, bool ship, int direction, int count,
        string ownerTag, string provinceId, float labelScale, Quaternion facing, int experienceTier = 0, bool transport = false)
    {
        if (battleRoot == null) return null;
        LabelRefs label = default;
        Vector3? initialPosition = null;
        // Find the source marker by its province, even when its battle form changes.
        bool seaProvince = MapManager.Instance?.GetProvince(provinceId)?.IsSea == true;
        string key = FindProfileLabelKey(provinceId, ownerTag, tier, experienceTier, seaProvince ? (bool?)transport : null);
        // Clone the exact owner's existing runtime label, including its font, background and flag.
        if ((_labels.TryGetValue(key, out LabelRefs source) || _inactiveLabelPool.TryGetValue(key, out source)) && source.root != null)
        {
            if (source.root.activeInHierarchy) initialPosition = source.root.transform.position + UnitLabelWorldOffset(source);
            GameObject clone = Instantiate(source.root, battleRoot.transform, false);
            if (clone == null) return null;
            if (!battleOriginalVisibility.ContainsKey(source.root)) battleOriginalVisibility[source.root] = source.root.activeSelf;
            source.root.SetActive(false);
            Text text = clone.GetComponentInChildren<Text>(true);
            SpriteRenderer icon = clone.GetComponentInChildren<SpriteRenderer>(true);
            Image flag = clone.transform.Find("Flag")?.GetComponent<Image>();
            label = new LabelRefs { root = clone, text = text, textRect = text != null ? text.rectTransform : null,
                bgRect = clone.transform.Find("BG")?.GetComponent<RectTransform>(),
                flagRoot = flag != null ? flag.gameObject : null, flagRect = flag != null ? flag.rectTransform : null,
                flagImage = flag, unitTypeImage = clone.transform.Find("UnitType")?.GetComponent<Image>(),
                experienceImage = clone.transform.Find("Experience")?.GetComponent<Image>(), unit = icon != null ? new UnitIconView { art = icon.transform, renderer = icon, province = provinceId } : null };
        }
        else label = CreateLabelVisual(battleRoot.transform, name, provinceId);
        if (label.root == null || label.unit?.renderer == null || label.text == null)
        {
            if (label.root != null) Destroy(label.root);
            return null;
        }
        label.root.name = name;
        label.root.transform.rotation = facing;
        label.root.transform.localScale = Vector3.one * labelScale;
        label.root.SetActive(true);
        foreach (Graphic graphic in label.root.GetComponentsInChildren<Graphic>(true))
            if (graphic != null) graphic.raycastTarget = false;
        UpdateLabelFlag(ref label, ownerTag, true);
        SetLabelExperience(label, experienceTier);
        SetUnitIcon(label, ownerTag, tier, ship, true, transport);
        label.unit.direction = direction;
        label.unit.renderer.sprite = GetUnitSprite(tier, ship, direction, transport: transport);
        label.unit.renderer.sortingOrder = _worldCanvas != null ? _worldCanvas.sortingOrder + 1 : 51;
        label.unit.renderer.sharedMaterial = battleMaterial;
        var unit = new BattleUnit { root = label.root.transform, art = label.unit.art,
            renderer = label.unit.renderer, count = label.text, label = label,
            side = Mathf.Cos(direction * Mathf.PI / 4f) < -.01f ? -1f : 1f,
            tier = Mathf.Clamp(tier, 1, 3), direction = direction, ship = ship, transport = ship && transport, initialPosition = initialPosition };
        SetBattleCount(unit, count);
        label.unit.animated = true;
        SetBattlePose(unit, 0, LandUnitMotion.Idle);
        return unit;
    }

    void SetBattleUnitForm(BattleUnit unit, bool ship, string owner, int direction)
    {
        if (unit?.label.unit == null || unit.art == null || unit.renderer == null) return;
        unit.ship = ship;
        unit.transport = ship && unit.transport;
        unit.direction = direction;
        SetUnitIcon(unit.label, owner, unit.tier, ship, true, unit.transport);
        unit.label.unit.direction = direction;
        ApplyLabelLayout(unit.label, unit.count != null ? unit.count.text : string.Empty,
            unit.label.flagRoot != null && unit.label.flagRoot.activeSelf);
        unit.size = unit.label.unit.size;
        unit.rest = unit.label.unit.rest;
        unit.side = Mathf.Cos(direction * Mathf.PI / 4f) < -.01f ? -1f : 1f;
        SetBattlePose(unit, 0, LandUnitMotion.Idle);
    }

    void ApplyBattleTroopSnapshot(ArmyManager.CombatReport report)
    {
        if (report == null || !report.hasPresentationState) return;
        SetBattleProvinceTroops(report.fromId, report.attackerTag, report.attackerTier, report.attackerSourceAfter, report.attackerExperience, report.attackerIsTransport);
        SetBattleProvinceTroops(report.toId, report.defenderTag, report.defenderTier, report.defenderTargetAfter, report.defenderExperienceAfter, report.defenderIsTransport);
        SetBattleProvinceTroops(report.toId, report.attackerTag, report.attackerTier, report.attackerTargetAfter, report.attackerExperienceAfter, report.attackerIsTransport);
    }

    void SetBattleProvinceTroops(string provinceId, string owner, int tier, int amount, int experienceTier = 0, bool transport = false)
    {
        ProvinceData province = MapManager.Instance?.GetProvince(provinceId);
        if (province == null || string.IsNullOrEmpty(owner) || _worldCanvas == null) return;
        string key = province.IsSea ? MakeSeaLabelKey(provinceId, owner, tier, experienceTier, transport)
            : MakeLandLabelKey(provinceId, "active_" + owner + "_" + tier + "_" + experienceTier);
        if (!_labels.TryGetValue(key, out LabelRefs label) || label.root == null)
        {
            if (amount <= 0) return;
            label = province.IsSea ? CreateLabel(key, province) : GetOrCreateStackedLabel(key, province, owner, true);
        }
        if (label.root == null) return;
        _labelOwnerTags[key] = owner;
        UpdateLabelFlag(ref label, owner, true);
        SetUnitIcon(label, owner, tier, province.IsSea, amount > 0, transport);
        SetLabelExperience(label, experienceTier);
        SetLandLabelText(ref label, FormatUnitCount(amount, tier, province.IsSea), Color.white);
        ApplyScale(label);
        PositionSeaLabel(key, label.root);
        bool visible = amount > 0 && ShouldShowTroopLabels() && IsProvinceOnScreen(province);
        label.root.SetActive(visible);
        if (battleOriginalVisibility.ContainsKey(label.root)) battleOriginalVisibility[label.root] = visible;
    }

    void SetBattleCount(BattleUnit unit, int count, bool force = true)
    {
        if (unit?.count == null) return;
        if (unit.displayedCount == count || (!force && Time.unscaledTime < unit.nextCountUpdate)) return;
        unit.displayedCount = count;
        unit.nextCountUpdate = Time.unscaledTime + 1f / 15f;
        string value = FormatUnitCount(count, unit.tier, unit.ship);
        if (unit.count.text != value)
            ApplyLabelLayout(unit.label, value, unit.label.flagRoot != null && unit.label.flagRoot.activeSelf);
        unit.size = unit.label.unit.size;
        unit.rest = unit.label.unit.rest;
    }

    void SetBattlePosition(BattleUnit unit, Vector3 position)
    {
        if (unit?.root == null || cam == null || mapQuad == null) return;
        Vector3 normal = mapQuad.transform.forward;
        if (Vector3.Dot(cam.transform.position - position, normal) < 0) normal = -normal;
        unit.root.position = position + normal * .16f - UnitLabelWorldOffset(unit.label);
    }

    void SetBattlePose(BattleUnit unit, float elapsed, LandUnitMotion motion)
    {
        if (unit?.art == null || unit.renderer == null) return;
        if (UnitAnimations(unit.ship, unit.transport) != null)
        {
            Sprite frame = GetUnitSprite(unit.tier, unit.ship, unit.direction, motion, elapsed, unit.transport);
            if (unit.renderer.sprite != frame) unit.renderer.sprite = frame;
            unit.art.localPosition = unit.rest;
            unit.art.localRotation = Quaternion.identity;
            return;
        }
        unit.renderer.sprite = GetUnitSprite(unit.tier, unit.ship, unit.direction, transport: unit.transport);
        bool fighting = motion == LandUnitMotion.Attack || motion == LandUnitMotion.Defend;
        float clock = elapsed * (fighting ? Mathf.PI * 6f : 7f) + (motion == LandUnitMotion.Defend ? Mathf.PI : 0);
        float wave = Mathf.Sin(clock);
        // Swing the weapon already present in the unit art; no extra sword geometry.
        float strike = Mathf.Max(0f, wave);
        unit.art.localPosition = unit.rest + new Vector3(fighting ? unit.side * strike * unit.size * .12f : 0,
            Mathf.Abs(wave) * unit.size * (fighting ? .025f : .035f), 0);
        unit.art.localRotation = Quaternion.Euler(0,0,
            fighting ? unit.side * Mathf.Lerp(-12f, 20f, strike) : wave * 2f);

    }
}
