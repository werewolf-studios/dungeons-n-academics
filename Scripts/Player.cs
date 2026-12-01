using Godot;
using Microsoft.VisualBasic;
using System;
using System.Diagnostics;

public partial class Player : CharacterBody3D
{
    // ///////////////////////////
    // Uses code from 3D tutorial
    // ///////////////////////////

    /* Unsure of use
    // Emitted when the player was hit by an enemy.
    [Signal]
    public delegate void HitEventHandler();
    */

    // How fast the player moves in meters per second.
    [Export]
    public int Speed { get; set; } = 14;

    // Full-speed traversal remains unchanged. Hold Walk for the authored walk/run ratio.
    [Export(PropertyHint.Range, "0.05,1,0.005")]
    public float WalkSpeedRatio { get; set; } = 0.37457144f;

    // Stick tilt below this walks; at or above it runs. Keys always count as full tilt.
    [Export(PropertyHint.Range, "0.1,1,0.05")]
    public float RunTiltThreshold { get; set; } = 0.75f;

    private ExplorationCharacterVisual maleVisual;
    private ExplorationCharacterVisual femaleVisual;
    private CameraFollower cameraFollower;

    public override void _Ready()
    {
        maleVisual = GetNodeOrNull<ExplorationCharacterVisual>("Pivot/Male-Character");
        femaleVisual = GetNodeOrNull<ExplorationCharacterVisual>("Pivot/Female-Character");
        ApplyCharacterVisibility();
        // Scenes without a follower (standalone tests) get null and keep world-axis mapping.
        cameraFollower = GetTree().GetFirstNodeInGroup("CameraFollower") as CameraFollower;
    }

    private void ApplyCharacterVisibility()
    {
        GetNode<Node3D>("Pivot/Male-Character").Visible = isCharacterMale;
        GetNode<Node3D>("Pivot/Female-Character").Visible = !isCharacterMale;
    }

    // The downward acceleration when in the air, in meters per second squared.
    [Export]
    public int FallAcceleration { get; set; } = 75;

    /* Assuming we won't have jumping
    // Vertical impulse applied to the character upon jumping in meters per second.
    [Export]
    public int JumpImpulse { get; set; } = 20;

    // Vertical impulse applied to the character upon bouncing over a mob in meters per second.
    [Export]
    public int BounceImpulse { get; set; } = 16;
    */

    private Vector3 _targetVelocity = Vector3.Zero;

    // Held Items
    public TilePickUp HeldPuzzlePart { get; set; }

    // Character swapping
    private bool isCharacterMale = true;
    public bool IsCharacterMale => isCharacterMale;

    // Prevent input spam
    private bool singlePressInteract;
    private bool singlePressCharacter;

    public override void _PhysicsProcess(double delta)
    {
        // Keys, D-pad and left stick combine into one analog vector (length 0..1, deadzone
        // applied). The vector is screen-relative: at camera yaw 0, Right is -X and Up is +Z.
        // Rotating it by the follower's yaw keeps Up = up-screen when a CameraZone swings
        // the camera.
        Vector2 move = Input.GetVector("(Overworld) Move Right", "(Overworld) Move Left",
            "(Overworld) Move Down", "(Overworld) Move Up");
        Vector3 direction = new Vector3(move.X, 0, move.Y);
        float cameraYaw = cameraFollower?.Rotation.Y ?? 0f;
        if (cameraYaw != 0f)
        {
            direction = direction.Rotated(Vector3.Up, cameraYaw);
        }
        float tilt = move.Length();

        // Direction is normalized so diagonals and partial tilt never exceed the chosen speed.
        if (direction != Vector3.Zero)
        {
            direction = direction.Normalized();
            // Setting the basis property will affect the rotation of the node.
            GetNode<Node3D>("Pivot").Basis = Basis.LookingAt(direction);

            // GetNode<AnimationPlayer>("AnimationPlayer").SpeedScale = 4;
        }
        else
        {
            // GetNode<AnimationPlayer>("AnimationPlayer").SpeedScale = 1;
        }

        // Ground Velocity
        bool walking = Input.IsActionPressed("(Overworld) Walk") || (tilt > 0 && tilt < RunTiltThreshold);
        float moveSpeed = Speed * (walking ? WalkSpeedRatio : 1.0f);
        _targetVelocity.X = direction.X * moveSpeed;
        _targetVelocity.Z = direction.Z * moveSpeed;

        // Vertical Velocity
        if (!IsOnFloor()) // If in the air, fall towards the floor. Literally gravity
        {
            _targetVelocity.Y -= FallAcceleration * (float)delta;
        }

        /* Assuming we won't have jumping
        // Jumping
        if (IsOnFloor() && Input.IsActionJustPressed("jump"))
        {
            _targetVelocity.Y = JumpImpulse;
        }
        */

        /* Unsure of use
        // Iterate through all collisions that occurred this frame.
        for (int index = 0; index < GetSlideCollisionCount(); index++)
        {
            // We get one of the collisions with the player.
            KinematicCollision3D collision = GetSlideCollision(index);

            // If the collision is with a mob.
            if (collision.GetCollider() is Mob mob)
            {
                // We check that we are hitting it from above.
                if (Vector3.Up.Dot(collision.GetNormal()) > 0.1f)
                {
                    // If so, we squash it and bounce.
                    mob.Squash();
                    _targetVelocity.Y = BounceImpulse;
                    // Prevent further duplicate calls.
                    break;
                }
            }
        }
        */

        // Moving the Character
        Velocity = _targetVelocity;
        MoveAndSlide();

        var pivot = GetNode<Node3D>("Pivot");
        pivot.Rotation = new Vector3(0, pivot.Rotation.Y, pivot.Rotation.Z);
        // pivot.Rotation = new Vector3(Mathf.Pi / 6.0f * Velocity.Y / JumpImpulse, pivot.Rotation.Y, pivot.Rotation.Z);

        // Check for object/enemy interactions
        CheckInteraction();

        // Remove this when settings are implemented
        SwapCharacter();

        // Real velocity excludes teleport distance and stops locomotion against walls.
        Vector3 realVelocity = GetRealVelocity();
        float horizontalSpeed = new Vector2(realVelocity.X, realVelocity.Z).Length();
        // Keep both poses current so swapping while moving never flashes a stale pose.
        maleVisual?.UpdateLocomotion(horizontalSpeed, walking);
        femaleVisual?.UpdateLocomotion(horizontalSpeed, walking);

        //Push Block Check
        CheckBoxCollision(direction);
        CheckEnemyCollision();
    }

    private void CheckEnemyCollision()
    {
        for (int i = 0; i < GetSlideCollisionCount(); i++)
        {
            if (GetSlideCollision(i).GetCollider() is EnemyWander enemy)
            {
                enemy.Interaction(this);
                break;
            }
        }
    }

    // Interactions with puzzles and enemies
    public void CheckInteraction()
    {
        if (Input.IsActionPressed("AttackInteract") && !singlePressInteract)
        {
            singlePressInteract = true;
            GD.Print("Checking");

            // Checks for objects in range within the interact group. The overlap list can
            // also contain StaticBody3D walls/floors, so cast per element instead of in the
            // foreach — a hard cast would throw and abort the whole interaction pass.
            foreach (Node3D body in GetNode<Area3D>("Pivot/InteractionCollider").GetOverlappingBodies())
            {
                GD.Print("Group Check");
                if (body is CharacterBody3D characterBody && characterBody.IsInGroup("Interactable"))
                {
                    GD.Print("Object Found");
                    characterBody.Call("Interaction", this);
                }
            }
        }

        if (!Input.IsActionPressed("AttackInteract")) { singlePressInteract = false; }
    }

    // This can be changed later to reflect settings
    // Currently used to test model rendering
    public void SwapCharacter()
    {
        if (Input.IsActionPressed("(Temporary) Swap Character") && !singlePressCharacter)
        {
            singlePressCharacter = true;

            if (isCharacterMale)
            {
                GD.Print("Swap to Female");
                isCharacterMale = false;
            }
            else
            {
                GD.Print("Swap to Male");
                isCharacterMale = true;
            }
            ApplyCharacterVisibility();
        }

        if (!Input.IsActionPressed("(Temporary) Swap Character")) { singlePressCharacter = false; }
    }

    /// <summary>
    /// Checks all Player collisions for a PushBlock and 
    /// calls the push method on the block
    /// </summary>
    /// <param name="motion"></param>
    public void CheckBoxCollision(Vector3 motion)
    {
        // Only push when moving roughly along one axis. Analog sticks are never exactly
        // cardinal, so allow up to ~22 degrees off-axis (PushBlock snaps the push to the
        // dominant axis); clear diagonals, like two keys held at once, still don't push.
        float along = Math.Max(Math.Abs(motion.X), Math.Abs(motion.Z));
        float across = Math.Min(Math.Abs(motion.X), Math.Abs(motion.Z));
        if (along < 0.0001f || across > along * 0.414f)
        {
            return;
        }

        for (int i = 0; i < GetSlideCollisionCount(); i++)
        {
            if (GetSlideCollision(i).GetCollider() is PushBlock box)
            {
                _ = box.Push(motion, false); // see note below
                break;
            }
        }
    }
}
