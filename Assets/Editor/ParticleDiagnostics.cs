using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 打印场景里所有 ParticleSystem 的性能相关配置。
/// 雨雪粒子若开了 Collision / Trigger 模块，新增碰撞体会触发粒子系统
/// 重建空间加速结构，表现为「一到新车站就卡」。
/// </summary>
public static class ParticleDiagnostics
{
    [MenuItem("Tools/BrokenTracks/⑦ 检查粒子系统性能配置", false, 16)]
    static void Check()
    {
        var systems = Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None);

        var log = new StringBuilder();
        log.AppendLine($"[粒子诊断] 场景里共 {systems.Length} 个 ParticleSystem");

        if (systems.Length == 0)
        {
            Debug.Log(log.ToString());
            return;
        }

        foreach (var ps in systems)
        {
            var main = ps.main;
            var col = ps.collision;
            var trig = ps.trigger;
            var emission = ps.emission;

            log.AppendLine($"── {ps.name}  (active={ps.gameObject.activeInHierarchy})");
            log.AppendLine($"   maxParticles={main.maxParticles}  alive={ps.particleCount}  " +
                           $"simSpace={main.simulationSpace}  playOnAwake={main.playOnAwake}");
            log.AppendLine($"   emission.enabled={emission.enabled}  rateOverTime={emission.rateOverTime.constant}");

            if (col.enabled)
            {
                log.AppendLine($"   ★ collision.enabled=True");
                log.AppendLine($"     type={col.type}  mode={col.mode}  quality={col.quality}");
                log.AppendLine($"     collidesWith={col.collidesWith}  dampen={col.dampen:F2}  lifetimeLoss={col.lifetimeLoss}");

                if (col.type == ParticleSystemCollisionType.Planes)
                    log.AppendLine("     ⚠ type = Planes：只与碰撞平面交互，完全不检测 BoxCollider！要改成 World");

                if (col.mode == ParticleSystemCollisionMode.Collision2D)
                    log.AppendLine("     ⚠ mode = 2D：3D 的 BoxCollider 不参与检测");

                if (col.collidesWith.value == -1)
                    log.AppendLine("     collidesWith = Everything（全选）");

                log.AppendLine("     ↑ Low 质量下粒子采样率会降低，部分粒子可能漏检");
            }
            else
            {
                log.AppendLine("   collision.enabled=False");
            }

            if (trig.enabled)
            {
                log.AppendLine($"   ★ trigger.enabled=True  inside={trig.inside}  outside={trig.outside}  " +
                               $"enter={trig.enter}  exit={trig.exit}");
                log.AppendLine("     ↑ 触发模块同样要跟踪碰撞体");
            }

            var sub = ps.subEmitters;
            if (sub.enabled)
                log.AppendLine($"   subEmitters.enabled=True  子发射器会在碰撞点额外生成粒子，进一步放大开销");
        }

        Debug.Log(log.ToString());
    }
}
