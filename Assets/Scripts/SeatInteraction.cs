using System.Collections;
using UnityEngine;

public class SeatInteraction : MonoBehaviour
{
    public Transform sitPoint;
    [SerializeField] bool isSitting = false;
    [SerializeField] GameObject sittingPlayer;

    [Tooltip("从座位上站起来的键。默认 Q——Esc 已经归暂停用")]
    [SerializeField] KeyCode standUpKey = KeyCode.Q;

    /// <summary>只读状态。驾驶舱等外部系统靠它判断座位上有没有人。</summary>
    public bool IsSitting => isSitting;
    public GameObject SittingPlayer => sittingPlayer;
    public void ToggleSit(GameObject player)
    {
        var loco = FindFirstObjectByType<BrokenTracks.PlayerLocomotionState>(FindObjectsInactive.Include);

        sittingPlayer = null;
        isSitting = !isSitting;

        var pc = player.GetComponent<PlayerController>();
        pc.canMove = !isSitting;
        if (isSitting)
            pc.allowInteraction = false;
        else
            StartCoroutine(EnableInteractionNextFrame(pc));

        // 状态机是唯一的权威。CharacterController 的开关也交给它管，
        // 别处再改会和它打架
        if (loco != null)
        {
            if (isSitting)
            {
                loco.Sit();
                loco.SetControllerEnabled(false);
            }
            else
            {
                loco.Stand();
                loco.SetControllerEnabled(true);
            }
        }

        var cam = player.transform.parent.GetComponentInChildren<CameraController>();
        cam.clampYaw = isSitting;
        cam.freeCameraYaw = isSitting;
        cam.minYaw = sitPoint.localEulerAngles.y - 50;
        cam.maxYaw = sitPoint.localEulerAngles.y + 50;
        player.GetComponent<Animator>().SetBool("Sitting", isSitting);


        cam.transform.localPosition =
            new Vector3(
                cam.transform.localPosition.x,
                cam.initialHeight + (isSitting ? -.3f : 0f),
                cam.transform.localPosition.z
                );

        player.transform.localRotation = Quaternion.Euler(
            new Vector3(0f, sitPoint.localEulerAngles.y, 0f)
            );

        GetComponent<Interactive>().action = isSitting ? "站起" : "坐下";
        if (isSitting)
        {
            player.transform.parent.position = sitPoint.position;

            PlayerUIBehavior.instance.actionPrompt.text = "按 " + 
                (isSitting ? standUpKey.ToString() : "E") 
                + " 以" + 
                GetComponent<Interactive>().action;

            PlayerUIBehavior.instance.actionPrompt.gameObject.SetActive(true);
            sittingPlayer = player;
        }
    }

    IEnumerator EnableInteractionNextFrame(PlayerController pc)
    {
        yield return null;   // 等过当前帧的 Update 阶段
        pc.allowInteraction = true;
    }


    private void Update()
    {
        if (!isSitting) return;

        if (Input.GetKeyDown(standUpKey) && sittingPlayer != null)
        {
            // 任何速度下都能站起。站起后由 TrainRider 的车厢局部姿态携带，
            // 速度限制只作用于「走出车厢到站台」，不作用于座位
            ToggleSit(sittingPlayer);
        }
    }
}
