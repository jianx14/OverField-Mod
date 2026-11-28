using UnityEngine;
public sealed class FreeFlyCamera : MonoBehaviour {
 public float speed=12f; public float sensitivity=2f;
 void Update(){ if(Input.GetMouseButton(1)){var a=transform.eulerAngles;a.x-=Input.GetAxis("Mouse Y")*sensitivity;a.y+=Input.GetAxis("Mouse X")*sensitivity;transform.eulerAngles=a;transform.position+=transform.TransformDirection(new Vector3(Input.GetAxisRaw("Horizontal"),(Input.GetKey(KeyCode.E)?1:0)-(Input.GetKey(KeyCode.Q)?1:0),Input.GetAxisRaw("Vertical")))*speed*(Input.GetKey(KeyCode.LeftShift)?4:1)*Time.unscaledDeltaTime;}}
}
