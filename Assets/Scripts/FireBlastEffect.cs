using UnityEngine;
[CreateAssetMenu(menuName = "Overpowered/Effects/Projectile")]
public sealed class FireBlastEffect : PowerEffect
{
    static Mesh sphere;
    /// VisualPreset.ProjectileTail: three shrinking spheres trailing the shot in its own palette colour (a comet tail, so the
    /// projectile and its direction read in one frame). Visual only: no colliders, no shadows, destroyed with the shot.
    static void Tail(Transform shot, Vector3 direction, Material material)
    {
        if (sphere == null) sphere = Resources.GetBuiltinResource<Mesh>("Sphere.fbx");
        shot.rotation = Quaternion.LookRotation(direction);
        float[] back = { .7f, 1.3f, 1.8f }, size = { .72f, .48f, .3f };
        for (int i = 0; i < back.Length; i++)
        {
            var go = new GameObject("Projectile tail " + i); go.transform.SetParent(shot, false);
            go.transform.localPosition = Vector3.back * back[i]; go.transform.localScale = Vector3.one * size[i];
            go.AddComponent<MeshFilter>().sharedMesh = sphere; var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
        }
    }
    public override bool Execute(PowerUser user, PowerRuntime power)
    {
        var d = power.Definition;
        // Resolve before creating the sphere (otherwise the aim query can hit its own projectile).
        Vector3 direction=user.AimDirection,origin=user.AimOrigin;
        float radius=d.ProjectileSize*.5f;
        foreach(var hit in Physics.OverlapSphere(origin,radius,~0,QueryTriggerInteraction.Ignore))
            if(hit.transform.root!=user.transform)return false;
        float offset=d.OriginOffset;
        foreach(var hit in Physics.SphereCastAll(origin,radius,direction,offset,~0,QueryTriggerInteraction.Ignore))
            if(hit.transform.root!=user.transform)offset=Mathf.Min(offset,Mathf.Max(0,hit.distance-.01f));
        var pool=FireProjectilePool.Instance??FireProjectilePool.Create(WorldSession.Instance);
        return pool.Launch(user,power,origin+direction*offset,direction);
        GameObject shot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        shot.name = d.DisplayName + " projectile";
        shot.transform.position = origin + direction * offset;
        shot.transform.localScale = Vector3.one * d.ProjectileSize;
        shot.GetComponent<Renderer>().sharedMaterial = CityMaterials.Get(d.PaletteColor);
        Rigidbody rb = shot.AddComponent<Rigidbody>(); rb.useGravity = false; rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        rb.linearVelocity = direction * d.ProjectileSpeed;
        Physics.IgnoreCollision(shot.GetComponent<Collider>(), user.GetComponent<CharacterController>());
        shot.AddComponent<PowerProjectile>().Initialize(user, power);
        var preset = VisualPreset.Current;
        if (VisualPreset.Active(preset) && preset.ProjectileTail) Tail(shot.transform, direction, CityMaterials.Get(d.PaletteColor));
        return true;
    }
}
public sealed class PowerProjectile : MonoBehaviour
{
    PowerUser owner; PowerDefinition definition; PowerStats stats; FireProjectilePool pool;
    Rigidbody body; SphereCollider sphere; FireProjectileVisual visual;
    bool exploded,returnPending,doubleBlast;float expires,emberAt,launchedAt;string credit;
    readonly RaycastHit[] visualHits=new RaycastHit[8];
    public FireProjectileVisual Visual=>visual;
    public Vector3 LaunchDirection {get;private set;}
    public Vector3 LastImpactPoint {get;private set;}
    public bool Exploded=>exploded;
    public void Bind(FireProjectilePool parent,FireProjectileVisual presentation)
    {pool=parent;visual=presentation;body=GetComponent<Rigidbody>();sphere=GetComponent<SphereCollider>();}
    public void Initialize(PowerUser user,PowerRuntime power,Vector3 direction)
    {
        owner=user;definition=power.Definition;stats=user.Stats(power);stats.Damage=user.RollDamage(stats.Damage);credit=user.Crediting;
        // RUN EVOLUTION: TWIN DETONATION detonates every 3rd blast twice. The counter lives on the player body, so a new
        // session starts the cycle over and the shared effect asset is never mutated.
        doubleBlast = RunMechanics.Has(RunMechanic.FireDoubleBlast) && (++user.RunCastCount % 3 == 0);
        LaunchDirection=direction;exploded=false;returnPending=false;
        expires=Time.time+stats.Duration;emberAt=Time.time+.1f;launchedAt=Time.time;
        sphere.radius=definition.ProjectileSize*.5f;sphere.enabled=true;
        visual.SetSize(definition.ProjectileSize);
        var camera=Camera.main;var rig=camera!=null?camera.GetComponent<ThirdPersonCamera>():null;
        visual.SetFirstPerson(rig!=null&&rig.FirstPerson);
        body.linearVelocity=direction*definition.ProjectileSpeed;
        UpdatePresentation();
    }
    void Update()
    {
        if(returnPending){Return();return;}
        if(Time.time>=expires){Return();return;}
        if(Time.time<emberAt)return;
        emberAt=Time.time+.14f;
        FeelDirector.Instance?.Particles?.Burst(transform.position-transform.forward*.18f,CityColor.Red,1);
    }
    void FixedUpdate()
    {
        if(!exploded&&body.linearVelocity.sqrMagnitude>.01f)
        {
            body.MoveRotation(Quaternion.LookRotation(body.linearVelocity.normalized));
            UpdatePresentation();
        }
    }
    void UpdatePresentation()
    {
        float clearance=.55f;
        int count=Physics.RaycastNonAlloc(transform.position,body.linearVelocity.normalized,visualHits,.55f,~0,QueryTriggerInteraction.Ignore);
        for(int i=0;i<count;i++)
            if(visualHits[i].collider!=sphere&&visualHits[i].collider.transform.root!=owner.transform)
                clearance=Mathf.Min(clearance,visualHits[i].distance);
        visual.Present(Time.time-launchedAt,Mathf.Clamp((clearance-.02f)/.45f,.3f,1f));
    }
    void OnCollisionEnter(Collision collision)
    {
        if (exploded) return; exploded = true;
        using (owner.Credit(credit))
        {
            CombatImpact.Blast(owner, transform.position, stats.Radius, stats.Force, stats.Damage, definition.UpwardForce,stats.Duration);
            if (doubleBlast)
                CombatImpact.Blast(owner, transform.position, stats.Radius * 1.3f, stats.Force * .8f, stats.Damage * .6f, definition.UpwardForce, stats.Duration);
        }
        LastImpactPoint=collision.contactCount>0?collision.GetContact(0).point:transform.position;
        Vector3 normal=collision.contactCount>0?collision.GetContact(0).normal:-transform.forward;
        pool.Impact(LastImpactPoint,normal,definition.Light);
        // Defer deactivation until Update so collision probes on the target and projectile see this same physics event.
        sphere.enabled=false;body.linearVelocity=Vector3.zero;visual.gameObject.SetActive(false);returnPending=true;
    }
    void Return()
    {
        returnPending=false;WorldLightingDirector.Instance?.ReleasePower(transform);
        owner=null;credit=null;body.linearVelocity=Vector3.zero;gameObject.SetActive(false);pool.Recycled++;
    }
}
