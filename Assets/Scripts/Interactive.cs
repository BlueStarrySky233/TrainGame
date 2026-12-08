using System;
using UnityEngine;
using UnityEngine.Events;

public class Interactive : MonoBehaviour
{
    public string action = "";

    public UnityEvent<GameObject> interaction;
}
