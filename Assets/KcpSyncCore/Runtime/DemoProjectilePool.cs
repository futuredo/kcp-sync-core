using UnityEngine;
using UnityEngine.Rendering;

namespace KcpSyncCore.Runtime
{
    /// <summary>
    /// 表现弹丸使用固定容量数组和循环覆盖槽位；开火时不 Instantiate/Destroy，
    /// 也不把命中表现反向写入服务器判定。池耗尽时覆盖最老槽位，保证展示压力可控。
    /// </summary>
    internal sealed class DemoProjectilePool
    {
        private const int Capacity = 24;
        private const float Speed = 18f;
        private readonly Transform[] _projectiles = new Transform[Capacity];
        private readonly TrailRenderer[] _trails = new TrailRenderer[Capacity];
        private readonly Vector3[] _velocity = new Vector3[Capacity];
        private readonly float[] _remaining = new float[Capacity];
        private int _cursor;

        public DemoProjectilePool(Transform parent, Material material)
        {
            // 所有 Unity 对象与 TrailRenderer 在启动阶段一次性建立。
            for (int i = 0; i < Capacity; i++)
            {
                GameObject projectile = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                projectile.name = "Pooled pulse " + i;
                projectile.transform.SetParent(parent, false);
                projectile.transform.localScale = Vector3.one * 0.16f;
                projectile.GetComponent<Renderer>().sharedMaterial = material;
                projectile.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
                Collider collider = projectile.GetComponent<Collider>();
                if (collider != null) Object.Destroy(collider);
                TrailRenderer trail = projectile.AddComponent<TrailRenderer>();
                trail.time = 0.18f;
                trail.startWidth = 0.11f;
                trail.endWidth = 0f;
                trail.sharedMaterial = material;
                trail.shadowCastingMode = ShadowCastingMode.Off;
                projectile.SetActive(false);
                _projectiles[i] = projectile.transform;
                _trails[i] = trail;
            }
        }

        public void Spawn(Vector3 origin, Vector3 target)
        {
            // 循环游标避免运行期集合扩容；该轨迹只是客户端即时反馈。
            int index = _cursor;
            _cursor = (_cursor + 1) % Capacity;
            Vector3 delta = target - origin;
            float distance = delta.magnitude;
            if (distance < 0.01f) delta = Vector3.forward;
            Transform projectile = _projectiles[index];
            projectile.gameObject.SetActive(true);
            projectile.position = origin;
            _velocity[index] = delta.normalized * Speed;
            _remaining[index] = Mathf.Max(0.2f, distance / Speed);
            _trails[index].Clear();
        }

        public bool Tick(float deltaTime)
        {
            bool impact = false;
            for (int i = 0; i < Capacity; i++)
            {
                if (_remaining[i] <= 0f) continue;
                _remaining[i] -= deltaTime;
                _projectiles[i].position += _velocity[i] * deltaTime;
                _projectiles[i].Rotate(240f * deltaTime, 320f * deltaTime, 0f, Space.Self);
                if (_remaining[i] <= 0f)
                {
                    _projectiles[i].gameObject.SetActive(false);
                    impact = true;
                }
            }
            return impact;
        }
    }
}
