using UnityEngine;

/// <summary>
/// Controlador en primera persona: caminar, correr, agacharse y saltar,
/// con aceleración/desaceleración gradual y cámara suavizada.
///
/// CONFIGURACIÓN:
/// 1. Crea un GameObject (el jugador) y añade este script. Se añade solo un CharacterController.
/// 2. Pon la cámara como HIJA del jugador y arrástrala al campo "Camera Transform".
/// 3. Funciona con cualquier pivote: la altura de pie y la posición de los pies se leen del
///    CharacterController (campos Height y Center del Inspector). Configúralo ahí.
/// 4. Quita el CapsuleCollider si usas una cápsula de Unity (choca con el CharacterController).
/// 5. Asigna la capa del jugador a "Player" y quítala de "Obstacle Mask" para que el chequeo
///    de techo (al levantarse) no choque con el propio jugador.
/// </summary>
[RequireComponent(typeof(CharacterController))]
public class Movimiento : MonoBehaviour
{
    [Header("Referencias")]
    [SerializeField] private Transform cameraTransform;
    [SerializeField] private Camera playerCamera;

    [Header("Mirada")]
    [Tooltip("Sensibilidad del ratón. Súbela o bájala a tu gusto.")]
    [SerializeField] private float mouseSensitivity = 2f;
    [Tooltip("Suavizado de la cámara. 0 = sin suavizado (directo). 15-25 = muy suave. Valores altos = más directo.")]
    [SerializeField, Range(0f, 60f)] private float lookSmoothing = 25f;
    [SerializeField] private float maxLookAngle = 85f;
    [SerializeField] private bool invertY = false;

    [Header("Velocidades (m/s)")]
    [SerializeField] private float walkSpeed = 3.5f;
    [SerializeField] private float sprintSpeed = 6f;
    [SerializeField] private float crouchSpeed = 1.8f;

    [Header("Suavidad del movimiento")]
    [Tooltip("Tiempo aproximado (s) para alcanzar la velocidad máxima en el suelo.")]
    [SerializeField] private float accelerationTime = 0.25f;
    [Tooltip("Tiempo aproximado (s) para detenerse en el suelo.")]
    [SerializeField] private float decelerationTime = 0.2f;
    [Tooltip("Multiplicador del tiempo de aceleración en el aire (más alto = menos control en el aire).")]
    [SerializeField] private float airControlTimeMultiplier = 2.5f;

    [Header("Salto y gravedad")]
    [SerializeField] private float jumpHeight = 1.1f;
    [SerializeField] private float gravity = -22f;
    [SerializeField] private float maxFallSpeed = 40f;
    [Tooltip("Tiempo extra para poder saltar justo después de dejar un borde.")]
    [SerializeField] private float coyoteTime = 0.12f;
    [Tooltip("Si pulsas saltar un poco antes de aterrizar, el salto se ejecuta al tocar el suelo.")]
    [SerializeField] private float jumpBufferTime = 0.12f;

    [Header("Agacharse")]
    [Tooltip("La altura de pie se toma del campo Height del CharacterController.")]
    [SerializeField] private float crouchHeight = 1.1f;
    [SerializeField] private float crouchTransitionSpeed = 9f;
    [SerializeField] private bool crouchIsToggle = false;
    [SerializeField] private LayerMask obstacleMask = ~0;

    [Header("Cámara")]
    [Tooltip("Distancia de los ojos al tope de la cabeza.")]
    [SerializeField] private float eyeOffsetFromTop = 0.15f;
    [SerializeField] private bool useHeadBob = true;
    [SerializeField] private float bobFrequency = 1.8f;
    [SerializeField] private float bobVerticalAmount = 0.03f;
    [SerializeField] private float bobHorizontalAmount = 0.015f;
    [SerializeField] private float bobSmoothing = 10f;
    [SerializeField] private float baseFov = 70f;
    [SerializeField] private float sprintFovBoost = 6f;
    [SerializeField] private float fovSmoothing = 6f;
    [Tooltip("Cuánto baja la cámara al aterrizar tras una caída.")]
    [SerializeField] private float landingDipAmount = 0.08f;

    [Header("Teclas")]
    [SerializeField] private KeyCode sprintKey = KeyCode.LeftShift;
    [SerializeField] private KeyCode crouchKey = KeyCode.LeftControl;
    [SerializeField] private KeyCode jumpKey = KeyCode.Space;

    // --- Estado interno ---
    private CharacterController controller;

    private float targetYaw;
    private float targetPitch;
    private float currentYaw;
    private float currentPitch;

    private Vector3 horizontalVelocity;
    private float verticalVelocity;

    private float coyoteTimer;
    private float jumpBufferTimer;
    private bool wasGrounded;
    private float lastAirVelocity;

    private bool isCrouching;
    private float currentHeight;
    private float standHeight;  // Se lee del CharacterController en Awake
    private float feetOffset;   // Posición local Y de los pies respecto al pivote (funciona con cualquier pivote)

    private float bobTimer;
    private Vector3 bobOffset;
    private float landingDip;
    private float landingDipVelocity;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();

        if (cameraTransform == null && Camera.main != null)
            cameraTransform = Camera.main.transform;
        if (playerCamera == null && cameraTransform != null)
            playerCamera = cameraTransform.GetComponent<Camera>();

        // Respetamos lo configurado en el Inspector: altura de pie y posición de los pies.
        standHeight = controller.height;
        feetOffset = controller.center.y - controller.height * 0.5f;
        crouchHeight = Mathf.Min(crouchHeight, standHeight);

        currentHeight = standHeight;
        ApplyControllerHeight(currentHeight);
    }

    private void Start()
    {
        LockCursor(true);

        currentYaw = targetYaw = transform.eulerAngles.y;
        currentPitch = targetPitch = 0f;

        if (playerCamera != null)
            playerCamera.fieldOfView = baseFov;
    }

    private void Update()
    {
        HandleCursorLock();

        HandleLook();
        HandleCrouch();
        HandleMovement();
        HandleCameraEffects();
    }

    // ------------------------------------------------------------------
    // MIRADA
    // ------------------------------------------------------------------
    private void HandleLook()
    {
        if (Cursor.lockState != CursorLockMode.Locked) return;

        // Input crudo del ratón (ya es un delta por frame, por eso NO se multiplica por deltaTime).
        float mouseX = Input.GetAxisRaw("Mouse X") * mouseSensitivity;
        float mouseY = Input.GetAxisRaw("Mouse Y") * mouseSensitivity * (invertY ? 1f : -1f);

        targetYaw += mouseX;
        targetPitch = Mathf.Clamp(targetPitch + mouseY, -maxLookAngle, maxLookAngle);

        if (lookSmoothing <= 0f)
        {
            currentYaw = targetYaw;
            currentPitch = targetPitch;
        }
        else
        {
            // Suavizado exponencial independiente del framerate.
            float t = 1f - Mathf.Exp(-lookSmoothing * Time.deltaTime);
            currentYaw = Mathf.Lerp(currentYaw, targetYaw, t);
            currentPitch = Mathf.Lerp(currentPitch, targetPitch, t);
        }

        transform.rotation = Quaternion.Euler(0f, currentYaw, 0f);
        if (cameraTransform != null)
            cameraTransform.localRotation = Quaternion.Euler(currentPitch, 0f, 0f);
    }

    // ------------------------------------------------------------------
    // AGACHARSE
    // ------------------------------------------------------------------
    private void HandleCrouch()
    {
        if (crouchIsToggle)
        {
            if (Input.GetKeyDown(crouchKey))
            {
                if (!isCrouching) isCrouching = true;
                else if (CanStandUp()) isCrouching = false;
            }
        }
        else
        {
            if (Input.GetKey(crouchKey)) isCrouching = true;
            else if (isCrouching && CanStandUp()) isCrouching = false;
        }

        float targetHeight = isCrouching ? crouchHeight : standHeight;
        float t = 1f - Mathf.Exp(-crouchTransitionSpeed * Time.deltaTime);
        currentHeight = Mathf.Lerp(currentHeight, targetHeight, t);

        if (Mathf.Abs(currentHeight - targetHeight) < 0.001f)
            currentHeight = targetHeight;

        ApplyControllerHeight(currentHeight);
    }

    private bool CanStandUp()
    {
        float radius = controller.radius * 0.95f;
        Vector3 origin = transform.position + Vector3.up * (feetOffset + currentHeight - radius);
        float distance = standHeight - currentHeight + 0.05f;

        return !Physics.SphereCast(origin, radius, Vector3.up, out _, distance,
            obstacleMask, QueryTriggerInteraction.Ignore);
    }

    private void ApplyControllerHeight(float height)
    {
        controller.height = height;
        // Los pies permanecen en su sitio; solo cambia la parte de arriba.
        controller.center = new Vector3(controller.center.x, feetOffset + height * 0.5f, controller.center.z);
    }

    // ------------------------------------------------------------------
    // MOVIMIENTO
    // ------------------------------------------------------------------
    private void HandleMovement()
    {
        bool grounded = controller.isGrounded;

        // Aterrizaje
        if (grounded && !wasGrounded)
        {
            float impact = Mathf.Abs(lastAirVelocity);
            if (impact > 4f)
                landingDip = Mathf.Min(landingDipAmount * (impact / 10f), landingDipAmount * 1.5f);
        }
        wasGrounded = grounded;

        // Coyote time y buffer de salto
        coyoteTimer = grounded ? coyoteTime : coyoteTimer - Time.deltaTime;
        if (Input.GetKeyDown(jumpKey)) jumpBufferTimer = jumpBufferTime;
        else jumpBufferTimer -= Time.deltaTime;

        // Input de movimiento (crudo, el suavizado lo hacemos nosotros)
        Vector2 input = new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
        if (input.sqrMagnitude > 1f) input.Normalize();

        bool wantsSprint = Input.GetKey(sprintKey) && input.y > 0.1f && !isCrouching;
        float targetSpeed = isCrouching ? crouchSpeed : (wantsSprint ? sprintSpeed : walkSpeed);

        Vector3 desiredVelocity = (transform.right * input.x + transform.forward * input.y) * targetSpeed;

        // Aceleración / desaceleración suaves
        bool hasInput = input.sqrMagnitude > 0.01f;
        float smoothTime = hasInput ? accelerationTime : decelerationTime;
        if (!grounded) smoothTime *= airControlTimeMultiplier;

        float rate = smoothTime > 0.0001f ? 1f / smoothTime : 1000f;
        // Curva de "ease": más rápido al inicio, se suaviza al llegar a la velocidad objetivo.
        float maxDelta = Mathf.Max(targetSpeed, sprintSpeed) * rate * Time.deltaTime;
        Vector3 diff = desiredVelocity - horizontalVelocity;
        float lerpT = 1f - Mathf.Exp(-rate * 3f * Time.deltaTime);
        Vector3 smoothed = horizontalVelocity + diff * lerpT;
        // Limitamos para evitar tirones y garantizar que converge.
        horizontalVelocity = Vector3.MoveTowards(horizontalVelocity, smoothed, maxDelta * 2f);
        if ((desiredVelocity - horizontalVelocity).sqrMagnitude < 0.0004f)
            horizontalVelocity = desiredVelocity;

        // Salto
        if (jumpBufferTimer > 0f && coyoteTimer > 0f && CanJump())
        {
            verticalVelocity = Mathf.Sqrt(jumpHeight * -2f * gravity);
            jumpBufferTimer = 0f;
            coyoteTimer = 0f;
            grounded = false;
        }

        // Gravedad
        if (grounded && verticalVelocity < 0f)
            verticalVelocity = -2f; // pega al suelo y mejora el chequeo de isGrounded
        else
            verticalVelocity = Mathf.Max(verticalVelocity + gravity * Time.deltaTime, -maxFallSpeed);

        lastAirVelocity = verticalVelocity;

        Vector3 velocity = horizontalVelocity + Vector3.up * verticalVelocity;
        controller.Move(velocity * Time.deltaTime);

        // Si algo bloquea el techo al saltar, cortamos la velocidad vertical.
        if ((controller.collisionFlags & CollisionFlags.Above) != 0 && verticalVelocity > 0f)
            verticalVelocity = 0f;
    }

    private bool CanJump()
    {
        // No permitir saltar agachado si no hay espacio para levantarse.
        return !isCrouching || CanStandUp();
    }

    // ------------------------------------------------------------------
    // EFECTOS DE CÁMARA (altura de ojos, head bob, FOV, aterrizaje)
    // ------------------------------------------------------------------
    private void HandleCameraEffects()
    {
        if (cameraTransform == null) return;

        float planarSpeed = new Vector3(horizontalVelocity.x, 0f, horizontalVelocity.z).magnitude;
        bool grounded = controller.isGrounded;

        // Head bob
        Vector3 targetBob = Vector3.zero;
        if (useHeadBob && grounded && planarSpeed > 0.1f)
        {
            float speedFactor = planarSpeed / walkSpeed;
            bobTimer += Time.deltaTime * bobFrequency * speedFactor * Mathf.PI * 2f;
            targetBob = new Vector3(
                Mathf.Cos(bobTimer * 0.5f) * bobHorizontalAmount,
                Mathf.Sin(bobTimer) * bobVerticalAmount,
                0f) * Mathf.Clamp01(speedFactor);
        }
        else if (planarSpeed <= 0.1f)
        {
            // Reinicia la fase suavemente para que no salte al volver a caminar.
            bobTimer = Mathf.Lerp(bobTimer, Mathf.Round(bobTimer / Mathf.PI) * Mathf.PI, Time.deltaTime * 6f);
        }
        bobOffset = Vector3.Lerp(bobOffset, targetBob, 1f - Mathf.Exp(-bobSmoothing * Time.deltaTime));

        // Recuperación del impacto de aterrizaje
        landingDip = Mathf.SmoothDamp(landingDip, 0f, ref landingDipVelocity, 0.18f);

        // Altura de ojos sigue la altura del controller
        float eyeHeight = feetOffset + currentHeight - eyeOffsetFromTop;
        cameraTransform.localPosition = new Vector3(0f, eyeHeight, 0f) + bobOffset - Vector3.up * landingDip;

        // FOV al correr
        if (playerCamera != null)
        {
            bool sprinting = planarSpeed > walkSpeed * 1.2f && !isCrouching;
            float targetFov = baseFov + (sprinting ? sprintFovBoost : 0f);
            playerCamera.fieldOfView = Mathf.Lerp(playerCamera.fieldOfView, targetFov,
                1f - Mathf.Exp(-fovSmoothing * Time.deltaTime));
        }
    }

    // ------------------------------------------------------------------
    // CURSOR
    // ------------------------------------------------------------------
    private void HandleCursorLock()
    {
        if (Input.GetKeyDown(KeyCode.Escape)) LockCursor(false);
        else if (Input.GetMouseButtonDown(0) && Cursor.lockState != CursorLockMode.Locked) LockCursor(true);
    }

    private static void LockCursor(bool locked)
    {
        Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
        Cursor.visible = !locked;
    }
}