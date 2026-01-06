#pragma warning disable 0067
#pragma warning disable 0618

#if !OPENCV_DONT_USE_WEBCAMTEXTURE_API
#if !(PLATFORM_LUMIN && !UNITY_EDITOR)

using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenCVForUnity.CoreModule;
using OpenCVForUnity.ImgprocModule;
using OpenCVForUnity.UnityIntegration;
using OpenCVForUnity.UnityIntegration.Helper.Source2Mat;
using UnityEngine;
using System;
using UnityEngine.Rendering;



#if UNITY_ANDROID && !DISABLE_USBCAMERA_API
using UnityEngine.Android;
#endif

namespace USBCameraWithOpenCVForUnity.UnityIntegration.Helper.Source2Mat
{
    /// <summary>
    /// A helper component class for obtaining camera frames from USB camera and converting them to OpenCV <c>Mat</c> format in real-time.
    /// </summary>
    /// <remarks>
    /// The <c>USBCamera2MatHelper</c> class captures video frames from a USB camera device on Android platform
    /// and converts each frame to an OpenCV <c>Mat</c> object every frame.
    ///
    /// This component is particularly useful for image processing tasks in Unity, such as computer vision applications,
    /// where real-time USB camera input in <c>Mat</c> format is required. It enables seamless integration of OpenCV-based
    /// image processing algorithms with Unity's USB camera input.
    ///
    /// <strong>Note:</strong> This component only works on Android platform. On other platforms, it falls back to the parent class behavior.
    /// By setting outputColorFormat to RGB, processing that does not include extra color conversion is performed.
    /// </remarks>
    /// <example>
    /// Attach this component to a GameObject and call <c>GetMat()</c> to retrieve the latest camera frame in <c>Mat</c> format.
    /// The helper class manages camera start/stop operations and frame updates internally.
    /// </example>
    public class USBCamera2MatHelper : WebCamTexture2MatHelper
    {

#if (UNITY_ANDROID && !UNITY_EDITOR) && !DISABLE_USBCAMERA_API
//#if UNITY_ANDROID && !DISABLE_USBCAMERA_API

        /// <summary>
        /// Set the frame rate of camera.
        /// </summary>
        public override float RequestedFPS
        {
            get { return _requestedFPS; }
            set
            {
                float _value = Mathf.Clamp(value, -1f, float.MaxValue);
                if (_requestedFPS != _value)
                {
                    _requestedFPS = _value;
                    if (hasInitDone)
                        Initialize(IsPlaying());
                    else if (isInitWaiting)
                        Initialize(autoPlayAfterInitialize);
                }
            }
        }

        /// <summary>
        /// FPS Manager for controlling frame update rate.
        /// </summary>
        private FpsManager fpsManager;

        /// <summary>
        /// The device ID for USB camera (fixed to 0 for the first camera).
        /// </summary>
        private const int DEVICE_ID = 0;

        /// <summary>
        /// The default frame format for USB camera.
        /// </summary>
        private const int FRAME_FORMAT_DEFAULT = 1;

        /// <summary>
        /// Reference to the active USBCamera2MatHelper instance (only one instance is allowed per scene).
        /// </summary>
        private static USBCamera2MatHelper _activeInstance = null;

        /// <summary>
        /// The Android Java object for USB camera plugin.
        /// </summary>
        private AndroidJavaObject _androidJavaObject;

        /// <summary>
        /// The raw texture from USB camera (equivalent to AARPlugin.rawTextures[deviceID]).
        /// This texture is created in GetFrame() and returned to caller.
        /// It is registered with Java side via setUnityTextureIDByDeviceID().
        /// </summary>
        private Texture2D _rawTexture;

        /// <summary>
        /// The display texture (equivalent to USBCamera.tempTexture2D).
        /// This texture is created in initialization and used to store the result from GetFrame().
        /// It is NOT registered with Java side.
        /// </summary>
        private Texture2D _displayTexture;

        /// <summary>
        /// List of supported sizes from USB camera.
        /// </summary>
        private List<string> _supportedSizes = new List<string>();

        /// <summary>
        /// Actual width of the camera (selected from supported sizes).
        /// </summary>
        private int _actualWidth;

        /// <summary>
        /// Actual height of the camera (selected from supported sizes).
        /// </summary>
        private int _actualHeight;

        /// <summary>
        /// Device name of the USB camera.
        /// </summary>
        private string _deviceName = "";

        /// <summary>
        /// List of all USB devices.
        /// </summary>
        private List<string> _allUSBDevice = new List<string>();

        /// <summary>
        /// Whether the mat that can be obtained with the GetMat method has been updated in this frame.
        /// This flag is changed after waiting until WaitForEndOfFrame in the coroutine.
        /// </summary>
        protected bool didUpdateThisFrame = false;

        /// <summary>
        /// Event to signal when frame data is ready for processing
        /// </summary>
        private ManualResetEventSlim frameDataReadyEvent;

        /// <summary>
        /// The waitForEndOfFrameCoroutine
        /// </summary>
        protected IEnumerator waitForEndOfFrameCoroutine;

        /// <summary>
        /// Current AsyncGPUReadbackRequest for direct data access.
        /// </summary>
        protected AsyncGPUReadbackRequest asyncGPUReadbackRequestBuffer;

        /// <summary>
        /// Awake is called when the script instance is being loaded.
        /// Initialize Android Java object and USB camera manager (only one instance is allowed per scene).
        /// </summary>
        protected virtual void Awake()
        {
            // Check if another instance already exists
            if (_activeInstance != null && _activeInstance != this)
            {
                Debug.LogError("USBCamera2MatHelper:: Multiple instances are not allowed. SetMaxDeviceCount is fixed to 1. This instance will not be initialized.");
                return;
            }

            // Set this instance as active
            _activeInstance = this;

            // Initialize Android Java object
            try
            {
                _androidJavaObject = new AndroidJavaObject("com.chaosikaros.unityplugin.Plugin");
            }
            catch (Exception e)
            {
                Debug.LogError("USBCamera2MatHelper:: Failed to create AndroidJavaObject: " + e);
                _activeInstance = null;
                return;
            }

            if (_androidJavaObject != null)
            {
                // Set Unity holder name (for UnitySendMessage callback)
                _androidJavaObject.Call<bool>("SetUnityHolderName", gameObject.name);

                // Set camera initialization time (default 2000ms)
                _androidJavaObject.Call<int>("SetCameraInitializationTime", 2000);

                // Create USB camera format with default size and FPS (will be updated later in _Initialize)
                // Note: CreateFormat must be called before CreateUSBCamera
                _androidJavaObject.Call<bool>("CreateFormat", DEVICE_ID, FRAME_FORMAT_DEFAULT,
                    RequestedWidth, RequestedHeight, 1, 30, 1.0f);

                // Set max device count to 1
                _androidJavaObject.Call<int>("SetMaxDeviceCount", 1);

                // Create USB camera manager
                _androidJavaObject.Call<bool>("CreateUSBCamera", "usb/001/002", "none", "none", "none", false);
            }
        }

        // Update is called once per frame
        protected override void Update()
        {
            if (hasInitDone && _androidJavaObject != null)
            {
                if (!isPlaying)
                    return;

                // Update FPSManager and execute process at regular intervals.
                fpsManager?.Update(Time.deltaTime, CallGetFrameAndReadback);
            }
        }

        /// <summary>
        /// Call GetFrame to update texture from USB camera and request AsyncGPUReadback.
        /// </summary>
        protected virtual void CallGetFrameAndReadback()
        {
            try
            {
                // Get frame (equivalent to AARPlugin.GetFrame(deviceID))
                // Note: GetFrame() returns rawTextures[deviceID], which is assigned to tempTexture2D in reference code
                _displayTexture = GetFrame(DEVICE_ID);

                // Check for GLES errors (equivalent to USBCamera error handling)
                if (_androidJavaObject != null)
                {
                    int glesError = _androidJavaObject.Call<int>("getGLESError");
                    if (glesError != 0)
                    {
                        Debug.LogWarning("USBCamera2MatHelper:: GLES error detected: " + glesError + ". Reinitializing...");
                        Initialize(IsPlaying());
                        return;
                    }
                }

                if (_displayTexture != null)
                {
                    // Create the AsyncGPUReadbackRequest
                    AsyncGPUReadback.Request(_displayTexture, 0, TextureFormat.RGBA32, (completedRequest) => { OnCompleteReadback(completedRequest); });
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("USBCamera2MatHelper:: Error in GetFrameAndReadback: " + e);
            }
        }

        /// <summary>
        /// Thread-safe callback method for completed AsyncGPUReadbackRequest.
        /// This method may be called from a background thread, so it stores the request
        /// for direct data access in the main thread.
        /// </summary>
        /// <param name="request">The completed AsyncGPUReadbackRequest.</param>
        protected virtual void OnCompleteReadback(AsyncGPUReadbackRequest request)
        {
            // Store the request for direct data access
            asyncGPUReadbackRequestBuffer = request;

            // Signal data availability to the main thread by resetting the event
            if (frameDataReadyEvent != null)
            {
                frameDataReadyEvent.Reset();
            }
        }

        /// <summary>
        /// Wait for end of frame coroutine to manage didUpdateThisFrame flag.
        /// </summary>
        protected virtual IEnumerator _WaitForFrameEndCoroutine()
        {
            while (true)
            {
                yield return new WaitForEndOfFrame();

                if (frameDataReadyEvent != null &&
                 !frameDataReadyEvent.IsSet)
                {
                    // If the data has been updated during this frame, the data is copied to baseMat.

                    if (asyncGPUReadbackRequestBuffer.hasError)
                    {
                        frameDataReadyEvent.Set();
                        continue;
                    }

#if !OPENCV_DONT_USE_UNSAFE_CODE
                    // Use the stored AsyncGPUReadbackRequest data directly
                    OpenCVMatUtils.CopyToMat(asyncGPUReadbackRequestBuffer.GetData<byte>(), baseMat);
#endif

                    Core.flip(baseMat, baseMat, 0);

                    // Data copying to baseMat completed.
                    frameDataReadyEvent.Set();

                    // Set the didUpdateThisFrame flag to true only during the frame following the frame in which the baseMat is updated.
                    didUpdateThisFrame = true;
                }
                else
                {
                    // After one frame, the didUpdateThisFrame flag is set to false.
                    didUpdateThisFrame = false;
                }
            }
        }

        /// <summary>
        /// Coroutine to get first frame asynchronously using AsyncGPUReadback.
        /// </summary>
        /// <returns>IEnumerator for coroutine.</returns>
        protected virtual IEnumerator _GetFirstFrameCoroutine()
        {
            bool isCompleted = false;
            AsyncGPUReadbackRequest request = default(AsyncGPUReadbackRequest);

            // Start AsyncGPUReadback request
            AsyncGPUReadback.Request(_displayTexture, 0, TextureFormat.RGBA32, (completedRequest) =>
            {
                request = completedRequest;
                isCompleted = true;
            });

            // Wait for completion
            while (!isCompleted)
            {
                yield return null;
            }

            // Convert to baseMat
            if (request.hasError)
            {
                Debug.LogError("USBCamera2MatHelper:: " + "GPU readback error detected during initialization.");
            }
            else
            {
#if !OPENCV_DONT_USE_UNSAFE_CODE
                // Use the AsyncGPUReadbackRequest data directly
                OpenCVMatUtils.CopyToMat(request.GetData<byte>(), baseMat);
#endif
                Core.flip(baseMat, baseMat, 0);
            }
        }

        /// <summary>
        /// Initialize this instance by coroutine.
        /// </summary>
        protected override IEnumerator _Initialize()
        {
            // Check if this is the active instance
            if (_activeInstance != this)
            {
                Debug.LogError("USBCamera2MatHelper:: This instance is not the active instance. Initialization aborted.");
                isInitWaiting = false;
                initCoroutine = null;
                yield break;
            }

            if (hasInitDone)
            {
                ReleaseResources();

                if (_onDisposed != null)
                    _onDisposed.Invoke();
            }

            isInitWaiting = true;

            // Wait one frame before starting initialization process
            yield return null;

            // Check if AsyncGPUReadback is supported
            bool useAsyncGPUReadback = SystemInfo.supportsAsyncGPUReadback;
#if OPENCV_DONT_USE_UNSAFE_CODE
            Debug.Log("USBCamera2MatHelper:: " + "OPENCV_DONT_USE_UNSAFE_CODE is defined, so AsyncGPUReadback is not supported");
            useAsyncGPUReadback = false;
#endif

            if (!useAsyncGPUReadback)
            {
                isInitWaiting = false;
                initCoroutine = null;

                if (_onErrorOccurred != null)
                    _onErrorOccurred.Invoke(Source2MatHelperErrorCode.ASYNC_GPU_READBACK_IS_NOT_SPPORTED, string.Empty);

                yield break;
            }

            if (_androidJavaObject == null)
            {
                isInitWaiting = false;
                initCoroutine = null;

                if (_onErrorOccurred != null)
                    _onErrorOccurred.Invoke(Source2MatHelperErrorCode.CAMERA_DEVICE_NOT_EXIST, "_androidJavaObject == null");

                yield break;
            }

            // Check camera permission (Android API 28+)
#if PLATFORM_ANDROID
            if (_androidJavaObject.Call<int>("GetAPILevel") >= 28 && !Permission.HasUserAuthorizedPermission(Permission.Camera))
            {
                Permission.RequestUserPermission(Permission.Camera);
                yield return new WaitForSeconds(0.5f);
            }
#endif

            // Request supported sizes from USB camera
            _supportedSizes.Clear();
            int sizeRequestWaitCount = 0;
            bool sizeRequested = false;
            while (!sizeRequested)
            {
                sizeRequested = _androidJavaObject.Call<bool>("RequireSupportedSizes", DEVICE_ID);
                if (sizeRequested)
                    break;

                if (sizeRequestWaitCount > TimeoutFrameCount)
                {
                    isInitWaiting = false;
                    initCoroutine = null;

                    if (_onErrorOccurred != null)
                        _onErrorOccurred.Invoke(Source2MatHelperErrorCode.CAMERA_DEVICE_NOT_EXIST, "RequireSupportedSizes timeout");

                    yield break;
                }
                sizeRequestWaitCount++;
                yield return null;
            }

            // Wait for supported sizes to be received
            int sizeWaitCount = 0;
            while (_supportedSizes.Count == 0)
            {
                if (sizeWaitCount > TimeoutFrameCount)
                {
                    isInitWaiting = false;
                    initCoroutine = null;

                    if (_onErrorOccurred != null)
                        _onErrorOccurred.Invoke(Source2MatHelperErrorCode.CAMERA_DEVICE_NOT_EXIST, "SupportedSizes timeout");

                    yield break;
                }
                sizeWaitCount++;
                yield return null;
            }

            // Select the closest size to requested size
            (int selectedWidth, int selectedHeight) = SelectClosestSize(RequestedWidth, RequestedHeight);
            _actualWidth = selectedWidth;
            _actualHeight = selectedHeight;

            // Update camera format with actual size and requested FPS (format and manager are already created in Awake())
            int requestedFPS = RequestedFPS < 0 ? 30 : (int)RequestedFPS;
            bool formatUpdated = _androidJavaObject.Call<bool>("CreateFormat", DEVICE_ID, FRAME_FORMAT_DEFAULT,
                _actualWidth, _actualHeight, 1, requestedFPS, 1.0f);
            if (!formatUpdated)
            {
                isInitWaiting = false;
                initCoroutine = null;

                if (_onErrorOccurred != null)
                    _onErrorOccurred.Invoke(Source2MatHelperErrorCode.CAMERA_DEVICE_NOT_EXIST, "CreateFormat timeout");

                yield break;
            }

            // Change camera size to selected size (this will apply the updated format)
            bool sizeChanged = _androidJavaObject.Call<bool>("ChangeSizes", DEVICE_ID, _actualWidth, _actualHeight, false);
            if (!sizeChanged)
            {
                // If ChangeSizes returns false, it means the size is already set or handler is not ready
                // Continue with initialization
                Debug.LogWarning("USBCamera2MatHelper:: ChangeSizes returned false. Size may already be set or handler not ready.");
            }

            // Wait for camera to be ready and get initial frame
            int initFrameCount = 0;
            bool isTimeout = false;
            Texture2D initialTexture = null;

            while (true)
            {
                if (initFrameCount > TimeoutFrameCount)
                {
                    isTimeout = true;
                    break;
                }

                // Try to get frame (GetFrame internally checks camera state)
                _displayTexture = GetFrame(DEVICE_ID);
                int glesError = _androidJavaObject.Call<int>("getGLESError");
                if (glesError != 0)
                {
                    Debug.LogWarning("USBCamera2MatHelper:: GLES error during initialization: " + glesError + ".");
                    _displayTexture = null;
                }
                if (_displayTexture != null && _displayTexture.width == _actualWidth && _displayTexture.height == _actualHeight)
                {
                    initialTexture = _displayTexture;
                    break;
                }

                initFrameCount++;
                yield return null;
            }

            if (isTimeout || initialTexture == null)
            {
                isInitWaiting = false;
                initCoroutine = null;

                if (_onErrorOccurred != null)
                    _onErrorOccurred.Invoke(Source2MatHelperErrorCode.TIMEOUT, string.Empty);

                yield break;
            }

            // Initialize baseMat and frameMat with actual size
            baseMat = new Mat(_actualHeight, _actualWidth, CvType.CV_8UC4, new Scalar(0, 0, 0, 255));


            if (baseColorFormat == OutputColorFormat)
            {
                frameMat = baseMat.clone();
            }
            else
            {
                frameMat = new Mat(baseMat.rows(), baseMat.cols(), CvType.CV_8UC(Source2MatHelperUtils.Channels(OutputColorFormat)), new Scalar(0, 0, 0, 255));
            }

            // Create the rotated frame mat if Rotate90Degree is enabled
            if (Rotate90Degree)
            {
                rotatedFrameMat = new Mat(frameMat.cols(), frameMat.rows(), CvType.CV_8UC(Source2MatHelperUtils.Channels(OutputColorFormat)), new Scalar(0, 0, 0, 255));
            }

            // Initialize FpsManager
            fpsManager = new FpsManager(RequestedFPS);

            // Clear the current request
            asyncGPUReadbackRequestBuffer = default(AsyncGPUReadbackRequest);

            // Initialize frameDataReadyEvent
            frameDataReadyEvent = new ManualResetEventSlim(false);

            Debug.Log("USBCamera2MatHelper:: " + " deviceName:" + _deviceName + " width:" + frameMat.width() + " height:" + frameMat.height());

            isInitWaiting = false;
            hasInitDone = true;
            initCoroutine = null;

            if (!autoPlayAfterInitialize)
            {
                Stop();
            }
            else
            {
                Play();
            }

            // Get first frame
            yield return StartCoroutine(_GetFirstFrameCoroutine());

            // Data copying to baseMat completed.
            frameDataReadyEvent.Set();

            didUpdateThisFrame = true;

            // Start a coroutine and wait for WaitForEndOfFrame. If already started, stop and then start.
            if (waitForEndOfFrameCoroutine != null) StopCoroutine(waitForEndOfFrameCoroutine);
            waitForEndOfFrameCoroutine = _WaitForFrameEndCoroutine();
            StartCoroutine(waitForEndOfFrameCoroutine);

            if (_onInitialized != null)
                _onInitialized.Invoke();
        }

        /// <summary>
        /// Start the active camera.
        /// </summary>
        public override void Play()
        {
            if (hasInitDone && _androidJavaObject != null)
            {
                if (_androidJavaObject.Call<bool>("OnStartPreview", DEVICE_ID))
                {
                    isPlaying = true;
                    isPaused = false; // Resume from paused state or start from stopped state
                    fpsManager.IsPaused = false;
                }
            }
        }

        /// <summary>
        /// Pause the active camera.
        /// </summary>
        public override void Pause()
        {
            if (hasInitDone && _androidJavaObject != null)
            {
                // Only change state if currently playing
                if (isPlaying)
                {
                    if (_androidJavaObject.Call<bool>("OnStopPreview", DEVICE_ID))
                    {
                        isPlaying = true;
                        isPaused = true;
                    }
                }
                // If stopped, no state change
                fpsManager.IsPaused = true;
            }
        }

        /// <summary>
        /// Stop the active camera.
        /// </summary>
        public override void Stop()
        {
            if (hasInitDone && _androidJavaObject != null)
            {
                if (_androidJavaObject.Call<bool>("OnStopPreview", DEVICE_ID))
                {
                    isPlaying = false;
                    isPaused = false; // Reset to stopped state
                    fpsManager.IsPaused = true;
                }
            }
        }

        /// <summary>
        /// Indicate whether the active camera device is currently front facng.
        /// </summary>
        /// <returns><c>true</c>, if the active camera device is front facng, <c>false</c> otherwise.</returns>
        public override bool IsFrontFacing()
        {
            return false;
        }

        /// <summary>
        /// Return the active camera device name.
        /// </summary>
        /// <returns>The active camera device name.</returns>
        public override string GetDeviceName()
        {
            if (!hasInitDone)
                return "";

            return _deviceName;
        }

        /// <summary>
        /// Return the active camera framerate.
        /// </summary>
        /// <returns>The active camera framerate.</returns>
        public override float GetFPS()
        {
            if (!hasInitDone)
                return -1f;

            return RequestedFPS;
        }

        /// <summary>
        /// Return the active WebcamTexture.
        /// </summary>
        /// <returns>The active WebcamTexture.</returns>
        public override WebCamTexture GetWebCamTexture()
        {
            return null;
        }

        /// <summary>
        /// Use this to check if the Mat has changed since the last frame. Since it would not make sense to do expensive video processing in each Update call, check this value before doing any processing.
        /// </summary>
        /// <returns><c>true</c>, if the Mat has been updated <c>false</c> otherwise.</returns>
        public override bool DidUpdateThisFrame()
        {
            if (!hasInitDone)
                return false;

            return didUpdateThisFrame;
        }

        /// <summary>
        /// Get the mat of the current frame.
        /// </summary>
        /// <remarks>
        /// The Mat object's type is 'CV_8UC4' or 'CV_8UC3' or 'CV_8UC1' (ColorFormat is determined by the outputColorFormat setting).
        /// Please do not dispose of the returned mat as it will be reused.
        /// </remarks>
        /// <returns>The mat of the current frame.</returns>
        public override Mat GetMat()
        {
            if (!hasInitDone)
            {
                return null;
            }

            if (frameMat != null && frameMat.IsDisposed)
            {
                Debug.LogWarning("USBCamera2MatHelper:: " + "Please do not dispose of the Mat returned by GetMat as it will be reused");
                frameMat = new Mat(baseMat.rows(), baseMat.cols(), CvType.CV_8UC(Source2MatHelperUtils.Channels(OutputColorFormat)));
            }
            if (rotatedFrameMat != null && rotatedFrameMat.IsDisposed)
            {
                Debug.LogWarning("USBCamera2MatHelper:: " + "Please do not dispose of the Mat returned by GetMat as it will be reused");
                rotatedFrameMat = new Mat(frameMat.cols(), frameMat.rows(), CvType.CV_8UC(Source2MatHelperUtils.Channels(OutputColorFormat)));
            }

            // Copy or convert color format
            if (baseColorFormat == OutputColorFormat)
            {
                baseMat.copyTo(frameMat);
            }
            else
            {
                Imgproc.cvtColor(baseMat, frameMat, Source2MatHelperUtils.ColorConversionCodes(baseColorFormat, OutputColorFormat));
            }

            // Apply transformations (Rotate90Degree, FlipVertical, FlipHorizontal)
            return Source2MatHelperUtils.ApplyMatTransformations(frameMat, rotatedFrameMat, FlipVertical, FlipHorizontal);
        }

        /// <summary>
        /// Create raw texture for USB camera by device ID.
        /// </summary>
        /// <param name="deviceID">Device ID.</param>
        private void CreatRawTextureByDeviceID(int deviceID)
        {
            if (_rawTexture != null)
            {
                Texture2D.Destroy(_rawTexture);
                _rawTexture = null;
            }

            _rawTexture = new Texture2D(_actualWidth, _actualHeight, TextureFormat.RGBA32, false, false);
            _rawTexture.wrapMode = TextureWrapMode.Clamp;
            _rawTexture.filterMode = FilterMode.Bilinear;

            if (_androidJavaObject != null)
            {
                _androidJavaObject.Call<bool>("setUnityTextureIDByDeviceID", deviceID, (int)_rawTexture.GetNativeTexturePtr());
            }
        }

        /// <summary>
        /// Get frame from USB camera (equivalent to AARPlugin.GetFrame()).
        /// </summary>
        /// <param name="deviceID">Device ID.</param>
        /// <returns>The texture from USB camera.</returns>
        private Texture2D GetFrame(int deviceID)
        {
            if (_androidJavaObject == null)
                return null;

            // Match reference code: check both getCameraState and previewing
            bool cameraState = _androidJavaObject.Call<bool>("getCameraState", 0, deviceID);
            if (cameraState)
            {
                // Create texture if needed (equivalent to AARPlugin.GetFrame texture creation)
                if (_rawTexture == null ||
                    _rawTexture.width != _actualWidth ||
                    _rawTexture.height != _actualHeight)
                {
                    CreatRawTextureByDeviceID(deviceID);
                }

                if (_rawTexture != null)
                {
                    // Match reference code: call getTextureID directly
                    // Note: Java side updateTexture() will check if unityTextureId[deviceID] != textureId
                    // and recreate FilterFBOTexture if needed
                    _androidJavaObject.Call<int>("getTextureID", deviceID, (int)_rawTexture.GetNativeTexturePtr());
                    GL.InvalidateState();

                    return _rawTexture;
                }
            }

            // Return null if camera is not ready (equivalent to AARPlugin.GetFrame else branch)
            return null;
        }

        /// <summary>
        /// Receive message from Android aar (called by UnitySendMessage).
        /// </summary>
        /// <param name="content">Message content.</param>
        public void FromAndroid(string content)
        {
            // Only process messages for the active instance
            if (_activeInstance != this)
                return;

            // Monitor USB camera device name events
            if (content.StartsWith("camera: ==;"))
            {
                int tempID = int.Parse(content.Split(';')[1]);
                if (tempID == DEVICE_ID)
                {
                    _deviceName = content.Split(';')[2];
                }
            }

            // Monitor USB camera supported sizes list events
            if (content.StartsWith("SupportedSizeList;"))
            {
                int tempID = int.Parse(content.Split(';')[1]);
                if (tempID == DEVICE_ID)
                {
                    InitSupportedSizes(content);
                }
            }

            // Monitor USB camera device list update events
            if (content.StartsWith("Device list update:"))
            {
                _allUSBDevice.Clear();
                string[] rawDeviceList = content.Split(':')[2].Split(';');
                for (int i = 0; i < rawDeviceList.Length; i++)
                {
                    if (rawDeviceList[i] != "")
                    {
                        _allUSBDevice.Add(rawDeviceList[i]);
                    }
                }
            }

            // Monitor USB camera connected events
            if (content.StartsWith("Connected:") && _allUSBDevice.IndexOf(_deviceName) != -1)
            {
                int tempID = int.Parse(content.Split(':')[1].Trim());
                if (tempID == DEVICE_ID)
                {
                    Debug.Log("USBCamera2MatHelper:: USB camera connected. Initializing...");

                    if (hasInitDone)
                        Initialize(IsPlaying());
                    else if (isInitWaiting)
                        Initialize(autoPlayAfterInitialize);
                    else
                        Initialize(true);
                }
            }

            // Monitor USB camera disconnected events
            if (content.StartsWith("Disconnect camera:"))
            {
                int tempID = int.Parse(content.Split(':')[1].Trim());
                if (tempID == DEVICE_ID)
                {
                    Debug.Log("USBCamera2MatHelper:: USB camera disconnected. Releasing resources...");

                    Dispose();
                }
            }

            //Debug.Log("USBCamera2MatHelper:: FromAndroid: " + content);
        }

        /// <summary>
        /// Initialize supported sizes from raw configs string.
        /// </summary>
        /// <param name="rawConfigs">Raw configs string from Android aar.</param>
        private void InitSupportedSizes(string rawConfigs)
        {
            List<string> options = rawConfigs.Split(';').ToList();
            _supportedSizes.Clear();
            for (int i = 2; i < options.Count; i++)
            {
                if (options[i] != "")
                    _supportedSizes.Add(options[i]);
            }
        }

        /// <summary>
        /// Select the closest size to requested size from supported sizes.
        /// </summary>
        /// <param name="requestedWidth">Requested width.</param>
        /// <param name="requestedHeight">Requested height.</param>
        /// <returns>Tuple of selected width and height.</returns>
        private (int width, int height) SelectClosestSize(int requestedWidth, int requestedHeight)
        {
            if (_supportedSizes.Count == 0)
            {
                // Fallback to requested size if no supported sizes available
                return (requestedWidth, requestedHeight);
            }

            int minDifference = int.MaxValue;
            int selectedWidth = requestedWidth;
            int selectedHeight = requestedHeight;

            foreach (string sizeStr in _supportedSizes)
            {
                string[] sizeParts = sizeStr.Split('-');
                if (sizeParts.Length != 2)
                    continue;

                if (!int.TryParse(sizeParts[0], out int width) || !int.TryParse(sizeParts[1], out int height))
                    continue;

                // Calculate difference (pixel count difference)
                int difference = Math.Abs(width * height - requestedWidth * requestedHeight);

                if (difference < minDifference)
                {
                    minDifference = difference;
                    selectedWidth = width;
                    selectedHeight = height;
                }
            }

            return (selectedWidth, selectedHeight);
        }

        /// <summary>
        /// Cancel WaitForEndOfFrame Coroutine.
        /// </summary>
        protected virtual void CancelWaitForEndOfFrameCoroutine()
        {
            if (waitForEndOfFrameCoroutine != null)
            {
                StopCoroutine(waitForEndOfFrameCoroutine);
                ((IDisposable)waitForEndOfFrameCoroutine).Dispose();
                waitForEndOfFrameCoroutine = null;
            }
        }

        /// <summary>
        /// To release the resources.
        /// </summary>
        protected override void ReleaseResources()
        {
            didUpdateThisFrame = false;

            CancelWaitForEndOfFrameCoroutine();

            // Dispose reset event
            if (frameDataReadyEvent != null)
            {
                frameDataReadyEvent.Dispose();
                frameDataReadyEvent = null;
            }

            // Clear the current request
            asyncGPUReadbackRequestBuffer = default(AsyncGPUReadbackRequest);

            if (_rawTexture != null)
            {
                Texture2D.Destroy(_rawTexture);
                _rawTexture = null;
            }

            if (_displayTexture != null)
            {
                Texture2D.Destroy(_displayTexture);
                _displayTexture = null;
            }

            // Note: Do not clear FromAndroid-managed fields here (_supportedSizes, _deviceName, _allUSBDevice)
            // These fields are managed by FromAndroid() and will be cleared in OnDestroy()
            // Only clear actual size values (these are set during initialization)
            _actualWidth = 0;
            _actualHeight = 0;

            base.ReleaseResources();
        }

        /// <summary>
        /// OnDestroy is called when the MonoBehaviour will be destroyed.
        /// Clean up Android Java object resources completely for scene independence.
        /// </summary>
        protected override void OnDestroy()
        {
            // Only cleanup if this is the active instance
            if (_activeInstance == this)
            {
                // Clean up Android Java object completely
                if (_androidJavaObject != null)
                {
                    _androidJavaObject.Call<bool>("OnStopPreview", DEVICE_ID);
                    _androidJavaObject.Call<bool>("OnDisconnectCamera", DEVICE_ID, _allUSBDevice.IndexOf(_deviceName));
                    _androidJavaObject.Call<bool>("OnDestroyAPP");
                    _androidJavaObject = null;
                }

                // Reset active instance for next scene
                _activeInstance = null;
            }

            // Clear FromAndroid-managed fields
            _supportedSizes.Clear();
            _deviceName = "";
            _allUSBDevice.Clear();

            // Call base OnDestroy to ensure proper cleanup
            base.OnDestroy();
        }

#endif

        /// <summary>
        /// Return the supported resolutions of the USB camera.
        /// </summary>
        /// <returns>Array of supported resolutions. Returns empty array if not initialized or on unsupported platforms.</returns>
        public Resolution[] GetSupportedResolutions()
        {
            if (!hasInitDone)
            {
                return new Resolution[0];
            }

#if (UNITY_ANDROID && !UNITY_EDITOR) && !DISABLE_USBCAMERA_API
//#if UNITY_ANDROID && !DISABLE_USBCAMERA_API
            if (_supportedSizes == null || _supportedSizes.Count == 0)
            {
                return new Resolution[0];
            }

            List<Resolution> resolutions = new List<Resolution>();
            foreach (string sizeStr in _supportedSizes)
            {
                string[] sizeParts = sizeStr.Split('-');
                if (sizeParts.Length != 2)
                    continue;

                if (int.TryParse(sizeParts[0], out int width) && int.TryParse(sizeParts[1], out int height))
                {
                    Resolution resolution = new Resolution();
                    resolution.width = width;
                    resolution.height = height;
                    resolutions.Add(resolution);
                }
            }

            return resolutions.ToArray();
#elif ((UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR)
            return webCamDevice.availableResolutions;
#else
            return new Resolution[0];
#endif
        }

    }
}

#endif
#endif
