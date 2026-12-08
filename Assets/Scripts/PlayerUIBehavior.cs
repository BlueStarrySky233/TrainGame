using TMPro;
using UnityEngine;

public class PlayerUIBehavior : MonoBehaviour
{
    public TextMeshProUGUI actionPrompt;
    public static PlayerUIBehavior instance;
    private void Awake()
    {
        instance = this;
    }
}
