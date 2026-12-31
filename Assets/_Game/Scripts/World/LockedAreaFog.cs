using UnityEngine;

namespace NG.World
{
    /// <summary>
    /// Dimman över ett låst område: mjuka moln som ligger platt strax över marken och driver sakta.
    /// De ligger lågt och platt så att de aldrig skymmer gatan. Skylten ovanpå ritas av GameUI.
    /// </summary>
    public class LockedAreaFog : MonoBehaviour
    {
        const float LifeSeconds = 16f;
        const float FadePart = 0.15f; // så stor del av livet som molnen tonar in respektive ut

        ParticleSystem _ps;

        /// <summary>size = områdets storlek i meter (x, z). center = mitten på marken.</summary>
        public static LockedAreaFog Create(Transform parent, Vector3 center, Vector2 size, Material material)
        {
            if (material == null) return null;
            var go = new GameObject("Fog");
            go.transform.SetParent(parent, false);
            go.transform.position = center + Vector3.up * 0.7f;
            var fog = go.AddComponent<LockedAreaFog>();
            fog.Build(size, material);
            return fog;
        }

        void Build(Vector2 size, Material material)
        {
            _ps = gameObject.AddComponent<ParticleSystem>();
            _ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            int count = Mathf.Clamp(Mathf.RoundToInt(size.x * size.y / 7f), 12, 90);
            if (NG.Game.DeviceTier.Current == NG.Game.DeviceTier.Tier.Low) count /= 2; // svaga telefoner

            var main = _ps.main;
            main.duration = LifeSeconds;
            main.loop = true;
            main.prewarm = true;
            main.startLifetime = LifeSeconds;
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(5f, 8f);
            main.startRotation = new ParticleSystem.MinMaxCurve(0f, Mathf.PI * 2f);
            main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 1f, 1f, 0.75f), new Color(0.84f, 0.9f, 1f, 0.75f));
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.useUnscaledTime = true;
            main.maxParticles = count + 10;

            var emission = _ps.emission;
            emission.rateOverTime = count / LifeSeconds;

            // Molnen är stora: håll deras mittpunkter en bit innanför kanten så att de inte flyter ut på gatan.
            var shape = _ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(Mathf.Max(1f, size.x - 5f), 0.8f, Mathf.Max(1f, size.y - 5f));

            var drift = _ps.velocityOverLifetime;
            drift.enabled = true;
            drift.space = ParticleSystemSimulationSpace.World;
            drift.x = new ParticleSystem.MinMaxCurve(-0.08f, 0.08f);
            drift.y = new ParticleSystem.MinMaxCurve(0f, 0f);
            drift.z = new ParticleSystem.MinMaxCurve(-0.08f, 0.08f);

            var fade = _ps.colorOverLifetime;
            fade.enabled = true;
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[]
                {
                    new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, FadePart),
                    new GradientAlphaKey(1f, 1f - FadePart), new GradientAlphaKey(0f, 1f)
                });
            fade.color = g;

            var r = GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = material;
            r.renderMode = ParticleSystemRenderMode.HorizontalBillboard;
            r.maxParticleSize = 10f; // annars krymper Unity stora moln när man zoomar in
            _ps.Play();
        }

        /// <summary>Området låstes upp: molnen skingras under ett par sekunder.</summary>
        public void Dissolve()
        {
            transform.SetParent(null, true);
            _ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            var particles = new ParticleSystem.Particle[_ps.particleCount];
            int n = _ps.GetParticles(particles);
            for (int i = 0; i < n; i++)
            {
                float left = Random.Range(0.4f, 1.8f);
                particles[i].startLifetime = left / FadePart; // hoppa direkt till uttoningen
                particles[i].remainingLifetime = left;
            }
            _ps.SetParticles(particles, n);
            Destroy(gameObject, 2.5f);
        }
    }
}
