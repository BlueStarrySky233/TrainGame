using UnityEngine;

public class ClockBehavior : MonoBehaviour
{
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Awake()
    {
        GetComponent<ToD_Clock>().gTimeOfDay = GameObject.Find("Weather/TimeOfDay");
        GetComponent<ToD_Clock>().clToDBase = 
            GetComponent<ToD_Clock>().gTimeOfDay.GetComponent<ToD_Base>();
    }

    private void OnEnable()
    {
        foreach (var c in FindObjectsByType<ToD_Clock>(FindObjectsSortMode.None))
        {
            c.enabled = false;
        }
        GetComponent<ToD_Clock>().enabled = true;
    }
}
