using UnityEngine;
using UnityEngine.SceneManagement;

namespace USBCameraWithOpenCVForUnityExample
{
    public class ShowLicense : MonoBehaviour
    {
        // Public Methods
        public void OnBackButtonClick()
        {
            SceneManager.LoadScene("USBCameraWithOpenCVForUnityExample");
        }
    }
}
