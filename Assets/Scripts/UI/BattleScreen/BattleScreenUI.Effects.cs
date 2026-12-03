using Game.Presentation;
using System.Collections;
using System.Collections.Generic;
using Game.Combat;
using Game.Units;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UI
{
    public partial class BattleScreenUI
    {
        private const float DamageFlashDuration = 0.25f;
        private const float DamageFlashHold = 0.08f;
        private const float DestroyedCardRiseDuration = 0.5f;
        private const float DestroyedCardRiseFraction = 0.15f;

        // Locks result acknowledgements and the sequence of Explosion challenges, never playback.
        private bool _isPresentingAttack;
        private Coroutine _explosionAttackRoutine;
        private int _attackPresentationGeneration;
        private readonly List<(RectTransform Layer, float ExpiresAt)> _attackEffectLayers =
            new List<(RectTransform Layer, float ExpiresAt)>();
        private readonly List<(UnitData Unit, double StartedAt)> _damageFlashes =
            new List<(UnitData Unit, double StartedAt)>();
        private double _visibleDamageFlashTime;
        private bool _damageFlashWasVisible;

        private bool DamageFlashCovered => _isPresentingAttack
            || (attackPopup != null && attackPopup.IsShowing)
            || (roundStartPopup != null && roundStartPopup.IsShowing);

        private BattleGridCellUI FindUnitCell(UnitData unit)
        {
            if (unit == null) return null;
            foreach (var cell in _cells) if (cell != null && cell.Unit == unit) return cell;
            return null;
        }

        internal static Color DamageFlashColor(Color color, float strength)
        {
            var red = new Color(color.r, color.g * 0.32f, color.b * 0.32f, color.a);
            return Color.Lerp(color, red, strength);
        }

        private static float DamageFlashStrength(float elapsed) =>
            1f - Mathf.InverseLerp(DamageFlashHold, DamageFlashDuration, elapsed);

        internal float DamageFlashStrengthFor(UnitData unit)
        {
            if (_damageFlashes.Count == 0 || DamageFlashCovered) return 0f;
            foreach (var flash in _damageFlashes)
                if (flash.Unit == unit)
                    return DamageFlashStrength((float)(_visibleDamageFlashTime - flash.StartedAt));
            return 0f;
        }

        private void StartAttackPresentation(BattleAttackApplication application)
        {
            PlayDestroyedCardEffects(application: application);
            if (application == null || _presentationSuppressed || panelRoot == null
                || !panelRoot.activeInHierarchy || _grid == null) return;

            PlaySurvivingCardFlash(application.Victim, application.Damage);
            foreach (var hit in application.SecondaryHits)
                PlaySurvivingCardFlash(hit.Victim, hit.Damage);
            PlayAttackEffects(application);
        }

        private void PlaySurvivingCardFlash(UnitData victim, int damage)
        {
            if (damage <= 0 || victim == null || victim.HitPointsCurrent <= 0
                || !_grid.TryFindPosition(victim, out _, out _)) return;
            var cell = FindUnitCell(victim);
            if (cell == null) return;

            _damageFlashes.RemoveAll(flash => flash.Unit == victim);
            _damageFlashes.Add((victim, _visibleDamageFlashTime));
            cell.SetDamageFlash(DamageFlashCovered ? 0f : 1f);
        }

        private void UpdateDamageFlashes()
        {
            // Counterattacks, explosion challenges and round prompts can cover the grid
            // as soon as a result closes. Count only the frames that show the flash.
            bool visible = !DamageFlashCovered;
            if (visible && _damageFlashWasVisible) _visibleDamageFlashTime += Time.unscaledDeltaTime;
            _damageFlashWasVisible = visible;

            for (int i = _damageFlashes.Count - 1; i >= 0; i--)
            {
                var flash = _damageFlashes[i];
                float strength = DamageFlashStrength((float)(_visibleDamageFlashTime - flash.StartedAt));
                FindUnitCell(flash.Unit)?.SetDamageFlash(visible ? strength : 0f);
                if (strength <= 0f) _damageFlashes.RemoveAt(i);
            }
        }

        private void PlayDestroyedCardEffects(UnitData executedHero = null, BattleAttackApplication application = null)
        {
            if (_presentationSuppressed || panelRoot == null || !panelRoot.activeInHierarchy || _grid == null
                || gridContainer == null || !(gridContainer.parent is RectTransform parent)) return;

            RectTransform layer = null;
            foreach (BattleGridCellUI cell in _cells)
            {
                UnitData unit = cell != null ? cell.Unit : null;
                // Use the old rendered cell for the art, and the live grid for removal.
                // Capture/Kill can remove a hero without writing zero HP.
                if (unit == null || (unit.HitPointsCurrent > 0 && unit != executedHero)
                    || _grid.TryFindPosition(unit, out _, out _))
                    continue;

                Image source = cell.CardArt;
                Sprite art = unit.Art;
                if (source == null || !source.isActiveAndEnabled || art == null) continue;
                if (layer == null)
                {
                    layer = CreateAttackEffectLayer(parent, "BattleCardDissolves");
                    layer.SetSiblingIndex(gridContainer.GetSiblingIndex() + 1);
                    // The dissolve retires each image. The layer is retired once empty.
                    _attackEffectLayers.Add((layer, float.PositiveInfinity));
                }
                cell.SetDamageFlash(0f);
                // A spent single-use launcher still dissolves. The red flash belongs to a hit or execution.
                bool flashBeforeDissolve = unit == executedHero
                    || application?.Removals.Exists(removal => removal.Unit == unit) == true;
                StartDestroyedCardEffect(source, art, layer, flashBeforeDissolve);
            }
        }

        private void StartDestroyedCardEffect(Image source, Sprite art, RectTransform layer, bool flashBeforeDissolve)
        {
            var visual = new GameObject("Destroyed Card", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)visual.transform;
            rect.pivot = source.rectTransform.pivot;
            AnchorToCard(rect, source.rectTransform, layer);

            var image = visual.GetComponent<Image>();
            image.sprite = art;
            image.preserveAspect = source.preserveAspect;
            image.raycastTarget = false;
            image.maskable = false;
            StartCoroutine(AnimateDestroyedCard(image, source.color, flashBeforeDissolve));
        }

        private IEnumerator AnimateDestroyedCard(Image image, Color original, bool flashBeforeDissolve)
        {
            if (flashBeforeDissolve)
            {
                double flashStartedAt = _visibleDamageFlashTime;
                for (float elapsed = 0f; elapsed < DamageFlashDuration;
                    elapsed = (float)(_visibleDamageFlashTime - flashStartedAt))
                {
                    if (image == null || !image.gameObject.activeInHierarchy) yield break;
                    image.enabled = !DamageFlashCovered;
                    image.color = DamageFlashColor(original, DamageFlashStrength(elapsed));
                    yield return null;
                }
            }

            if (image == null || !image.gameObject.activeInHierarchy) yield break;
            var material = CardDissolveEffect.CreateMaterial(image.sprite, original, overlay: true);
            if (material == null)
            {
                Destroy(image.gameObject);
                yield break;
            }

            image.color = Color.white;
            image.material = material;
            image.enabled = true;
            CardDissolveEffect.Play(image.gameObject, material);
            if (!flashBeforeDissolve) yield break;

            RectTransform rect = image.rectTransform;
            Vector2 start = rect.anchoredPosition;
            float startedAt = Time.unscaledTime;
            while (image != null && image.isActiveAndEnabled)
            {
                float progress = Mathf.Clamp01((Time.unscaledTime - startedAt) / DestroyedCardRiseDuration);
                float rise = Mathf.SmoothStep(0f, rect.rect.height * DestroyedCardRiseFraction, progress);
                rect.anchoredPosition = start + Vector2.up * rise;
                if (progress >= 1f) yield break;
                yield return null;
            }
        }

        private static RectTransform CreateAttackEffectLayer(RectTransform parent, string name)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(LayoutElement));
            var layer = (RectTransform)go.transform;
            layer.SetParent(parent, false);
            layer.anchorMin = Vector2.zero;
            layer.anchorMax = Vector2.one;
            layer.offsetMin = layer.offsetMax = Vector2.zero;
            go.GetComponent<LayoutElement>().ignoreLayout = true;
            return layer;
        }

        private static void AnchorToCard(RectTransform anchor, RectTransform card, RectTransform layer)
        {
            anchor.SetParent(layer, false);
            anchor.anchorMin = Rect.PointToNormalized(layer.rect,
                layer.InverseTransformPoint(card.TransformPoint(card.rect.min)));
            anchor.anchorMax = Rect.PointToNormalized(layer.rect,
                layer.InverseTransformPoint(card.TransformPoint(card.rect.max)));
            anchor.offsetMin = anchor.offsetMax = Vector2.zero;
        }

        private void PlayAttackEffects(BattleAttackApplication application)
        {
            if (!HasInteractiveParticipant || application == null) return;
            bool secondaryBerserk = false;
            foreach (var hit in application.SecondaryHits)
            {
                if (hit.BerserkTriggered) { secondaryBerserk = true; break; }
            }
            if (!secondaryBerserk && !application.BerserkTriggered &&
                application.InterceptedBy == null && !application.ShockTriggered) return;
            var parent = gridContainer != null ? gridContainer.parent as RectTransform : transform as RectTransform;
            if (parent == null) return;

            var layer = CreateAttackEffectLayer(parent, "BattleSkillEffects");
            float duration = 0f;
            var anchors = new Dictionary<UnitData, RectTransform>();

            // Grid refresh can replace the card in a cell. Copy its rectangle in normalized
            // layer coordinates so the effect survives the refresh and resizes with the canvas.
            RectTransform Anchor(UnitData unit)
            {
                if (unit == null) return null;
                if (anchors.TryGetValue(unit, out var existing)) return existing;
                var cell = FindUnitCell(unit);
                if (cell == null || cell.RectTransform == null) return null;
                var card = cell.RectTransform;
                var anchor = (RectTransform)new GameObject("EffectCard", typeof(RectTransform)).transform;
                AnchorToCard(anchor, card, layer);
                anchors.Add(unit, anchor);
                return anchor;
            }
            void Overlay(UnitData unit, BattleSkillEffect.Kind skill)
            {
                var anchor = Anchor(unit);
                if (anchor == null) return;
                BattleSkillEffect.Show(anchor, Time.unscaledTime, skill);
                duration = Mathf.Max(duration, BattleSkillEffect.Duration);
            }

            if (application.BerserkTriggered) Overlay(application.Victim, BattleSkillEffect.Kind.Berserk);
            if (application.InterceptedBy != null) Overlay(application.InterceptedBy, BattleSkillEffect.Kind.Bodyguard);
            if (application.ShockTriggered) Overlay(application.Victim, BattleSkillEffect.Kind.Shock);

            // Splash and Scorcher victims can also show the Berserk reaction overlay.
            foreach (var hit in application.SecondaryHits)
                if (hit.BerserkTriggered) Overlay(hit.Victim, BattleSkillEffect.Kind.Berserk);
            if (duration > 0f) _attackEffectLayers.Add((layer, Time.unscaledTime + duration));
            else { layer.gameObject.SetActive(false); Destroy(layer.gameObject); }
        }

        private IEnumerator PresentExplosionHit(BattleAttackApplication application)
        {
            _isPresentingAttack = false;
            StartAttackPresentation(application);
            RefreshGrid();
            _isPresentingAttack = true;
            yield break;
        }

        private void RetireFinishedAttackEffects()
        {
            for (int i = _attackEffectLayers.Count - 1; i >= 0; i--)
            {
                var effect = _attackEffectLayers[i];
                if (effect.Layer != null && effect.Layer.childCount > 0 && Time.unscaledTime < effect.ExpiresAt) continue;
                if (effect.Layer != null)
                { effect.Layer.gameObject.SetActive(false); Destroy(effect.Layer.gameObject); }
                _attackEffectLayers.RemoveAt(i);
            }
        }
        private void CancelAttackPresentation()
        {
            _attackPresentationGeneration++;
            if (_explosionAttackRoutine != null) StopBattleRoutine(_explosionAttackRoutine);
            _explosionAttackRoutine = null;
            _isPresentingAttack = false;
            foreach (var flash in _damageFlashes)
                FindUnitCell(flash.Unit)?.SetDamageFlash(0f);
            _damageFlashes.Clear();
            _damageFlashWasVisible = false;
            _visibleDamageFlashTime = 0d;
            foreach (var effect in _attackEffectLayers)
                if (effect.Layer != null)
                { effect.Layer.gameObject.SetActive(false); Destroy(effect.Layer.gameObject); }
            _attackEffectLayers.Clear();
        }
        private void OnDisable()
        {
            UIFocusUtility.SetModal(this, null);
            CancelAiArrangement();
            CancelMovePresentation();
            CancelAttackPresentation();
        }
    }
}
