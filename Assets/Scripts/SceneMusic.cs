using UnityEngine;

/// <summary>
/// Background music of a scene. Put it on the "Music" object, next to its AudioSource and MusicSource.
/// The track is the AudioSource "Audio Clip". If that slot is empty, the file
/// Assets/Resources/Music/&lt;Resource Name&gt; is used instead.
/// The volume follows the Music slider.
///
/// The music never cuts between scenes: the first Music object stays alive when the scene changes.
/// If the next scene has the SAME track, that scene's Music object is dropped and the music just goes on.
/// If the next scene has ANOTHER track (the days), the new one replaces the old one.
/// </summary>
[RequireComponent(typeof(AudioSource))]
public class SceneMusic : MonoBehaviour
{
    [Tooltip("File name in Assets/Resources/Music (used only if the AudioSource has no clip)")]
    [SerializeField] private string resourceName = "music_menu";

    private static SceneMusic current;

    private void Awake()
    {
        AudioSource source = GetComponent<AudioSource>();
        source.loop = true;
        source.spatialBlend = 0f;
        if (source.clip == null) source.clip = Resources.Load<AudioClip>("Music/" + resourceName);

        if (current != null && current != this)
        {
            AudioSource old = current.GetComponent<AudioSource>();
            if (old != null && old.clip == source.clip && old.isPlaying)
            {
                // Same track: the music in the old object goes on without a cut
                Destroy(gameObject);
                return;
            }
            Destroy(current.gameObject);
        }

        current = this;
        if (source.clip == null) return;

        transform.SetParent(null);
        DontDestroyOnLoad(gameObject);
        if (!source.isPlaying) source.Play();
    }

    private void OnDestroy()
    {
        if (current == this) current = null;
    }
}
