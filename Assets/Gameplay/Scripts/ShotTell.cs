using UnityEngine;
using UnityEngine.Rendering;

public class ShotTell : MonoBehaviour
{
    public float flashDuration = 0.08f;
    public float flashSize = 0.35f;
    public Color flashColor = new Color(1f, 0.85f, 0.3f);
    public float muzzleDistance = 0.6f;
    public float muzzleHeight = 0.25f;
    public float recoilDistance = 0.12f;
    public float recoilDuration = 0.12f;
    public AudioClip sound;

    Transform m_visual;
    Vector3 m_visualBase;
    Vector3 m_recoilDirection;
    float m_recoilTime = -1f;
    AudioSource m_audio;

    void Awake()
    {
        if (transform.childCount > 0)
        {
            m_visual = transform.GetChild(0);
            m_visualBase = m_visual.localPosition;
        }
    }

    public void Fire(Vector3 direction)
    {
        direction.y = 0f;
        if (direction.sqrMagnitude < 0.0001f) direction = transform.forward;
        direction.Normalize();

        SpawnFlash(transform.position + direction * muzzleDistance + Vector3.up * muzzleHeight);

        if (m_visual != null)
        {
            m_recoilDirection = transform.InverseTransformDirection(-direction);
            m_recoilTime = 0f;
        }

        if (sound != null)
        {
            if (m_audio == null)
            {
                m_audio = gameObject.AddComponent<AudioSource>();
                m_audio.playOnAwake = false;
                m_audio.spatialBlend = 0f;
            }
            m_audio.PlayOneShot(sound);
        }
    }

    void LateUpdate()
    {
        if (m_visual == null || m_recoilTime < 0f) return;

        m_recoilTime += Time.deltaTime;
        float t = Mathf.Clamp01(m_recoilTime / recoilDuration);
        float kick = Mathf.Sin(t * Mathf.PI) * recoilDistance;
        m_visual.localPosition = m_visualBase + m_recoilDirection * kick;

        if (t >= 1f)
        {
            m_visual.localPosition = m_visualBase;
            m_recoilTime = -1f;
        }
    }

    void OnDisable()
    {
        if (m_visual != null) m_visual.localPosition = m_visualBase;
        m_recoilTime = -1f;
    }

    void SpawnFlash(Vector3 position)
    {
        GameObject flash = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        flash.name = "ShotFlash";
        DestroyImmediate(flash.GetComponent<Collider>());
        flash.transform.position = position;
        flash.transform.localScale = Vector3.one * flashSize;

        MeshRenderer renderer = flash.GetComponent<MeshRenderer>();
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        Material material = renderer.material;
        material.color = flashColor;
        material.EnableKeyword("_EMISSION");
        material.SetColor("_EmissionColor", flashColor * 4f);

        Light light = flash.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = flashColor;
        light.range = 4f;
        light.intensity = 3f;
        light.shadows = LightShadows.None;

        flash.AddComponent<ShotFlash>().Init(flashDuration, flashSize);
    }
}

public class ShotFlash : MonoBehaviour
{
    float m_duration;
    float m_size;
    float m_age;
    Light m_light;
    float m_intensity;

    public void Init(float duration, float size)
    {
        m_duration = Mathf.Max(0.01f, duration);
        m_size = size;
        m_light = GetComponent<Light>();
        if (m_light != null) m_intensity = m_light.intensity;
    }

    void Update()
    {
        m_age += Time.deltaTime;
        float t = Mathf.Clamp01(m_age / m_duration);
        transform.localScale = Vector3.one * Mathf.Lerp(m_size, 0f, t);
        if (m_light != null) m_light.intensity = Mathf.Lerp(m_intensity, 0f, t);

        if (t >= 1f)
        {
            Renderer rend = GetComponent<Renderer>();
            if (rend != null) Destroy(rend.material);
            Destroy(gameObject);
        }
    }
}
