using System.Collections.Generic;
using UnityEngine;

/// Adapter only. Animator owns the base skeleton; LateUpdate owns visual root lean and
/// weighted flight bones. Physics roots, controller, resource accounting stay outside.
[DefaultExecutionOrder(50)]
public sealed class HumanoidPresentation : MonoBehaviour
{
    public Animator Animator { get; private set; }
    public HumanoidRigging Rigging { get; private set; }
    public bool ActionActive => Time.time < actionUntil;
    public bool IsDead => dead;
    public bool FrozenOverlay { get; set; }
    public HumanoidAnimationTuning Tuning { get; private set; }
    public Transform PoseRoot { get; private set; }
    public float FlightWeight { get; private set; }
    public float ForwardFlight { get; private set; }
    public float PanicWeight { get; private set; }
    public float MeasuredSpeed { get; private set; }
    public float ReferenceMeshHeight { get; private set; }
    public float ModelScale { get; private set; }
    public string State { get; private set; }
    public int HitCount { get; private set; }
    public int DeathCount { get; private set; }
    public int DoubleJumpCount { get; private set; }
    public int ClimbReleaseCount { get; private set; }
    public float LastAnimationImpactTime { get; private set; }=-1;
    public int LastAnimationImpactFrame { get; private set; }=-1;
    public float LastKickAnimationImpactTime { get; private set; }=-1;
    public int LastKickAnimationImpactFrame { get; private set; }=-1;
    public float LastMarteloAnimationImpactTime { get; private set; }=-1;
    public int LastMarteloAnimationImpactFrame { get; private set; }=-1;
    /// NPC telegraphed attack: clip state started at windup start, the fitted playback rate, and when the clip's
    /// impact marker was actually evaluated (compare with CityNpc.LastReleaseTime/Frame).
    public string AttackState { get; private set; }
    public float AttackFittedRate { get; private set; }
    public float LastAttackImpactTime { get; private set; }=-1;
    public int LastAttackImpactFrame { get; private set; }=-1;
    /// "Landing squash (visual only)": the visual root. Archetype silhouette scale lives here, never on the physics root.
    public Transform VisualRoot { get; private set; }
#if UNITY_EDITOR
    public HeroPresentationState? VerificationState;
    public void VerificationPretendIdle(float seconds){lastActiveTime=Time.time-seconds;}
#endif
    SuperHeroController hero;CityNpc npc;
    WorldSession world;PowerUser powers;Vector3 neutralHipsPosition;
    float actionUntil, phase, lean, actionYaw, attackImpactSeconds, attackEndSeconds, attackFollowRate, lastActiveTime, bossWindupOverride=-1f;
    bool dead, punchMarkerPending, kickMarkerPending, marteloMarkerPending, attackMarkerPending, deferredHit, deferredStrongHit;
    Vector3 stableClimbNormal;
    Quaternion climbFacing=Quaternion.identity;
    AnimationClip attackClip;string attackMarkerState;
    readonly Dictionary<Transform,Quaternion> neutral=new Dictionary<Transform,Quaternion>();
    public static HumanoidPresentation Create(GameObject owner,float height,SuperHeroController hero=null,CityNpc npc=null,HeroDefinition definition=null)
    {
        var tuning=definition!=null&&definition.Animation!=null?definition.Animation:Resources.Load<HumanoidAnimationTuning>("HumanoidAnimationTuning");
        if(tuning==null||tuning.Model==null||tuning.Controller==null)throw new System.InvalidOperationException("Run Overpowered > Animation > Build shared humanoid presentation first.");
        var squash=new GameObject("Landing squash (visual only)").transform;squash.SetParent(owner.transform,false);
        var pose=new GameObject("Humanoid pose (visual only)").transform;pose.SetParent(squash,false);
        // NPC look (data): the shared mannequin, or with SidekickNpcs a Sidekick body picked per NPC from NpcLooks.
        var look=npc!=null&&tuning.SidekickNpcs&&tuning.NpcLooks!=null&&tuning.NpcLooks.Length>0?tuning.NpcLooks[(owner.GetEntityId().GetHashCode()&int.MaxValue)%tuning.NpcLooks.Length]:null;
        var model=Instantiate(definition!=null&&definition.CharacterPrefab!=null?definition.CharacterPrefab:look!=null?look.Prefab:tuning.Model,pose);model.name=definition!=null?definition.DisplayName:look!=null?look.Prefab.name:"Shared Mixamo humanoid";
        var animator=model.GetComponent<Animator>();animator.enabled=false;
        var renderers=model.GetComponentsInChildren<SkinnedMeshRenderer>();
        var suit=definition!=null?definition.Suit:look;
        if(suit!=null)foreach(var r in renderers)suit.ApplyBody(r);
        // Skin bounds are conservative animation envelopes, not actual character proportions.
        // Measure the imported reference pose's vertices once at spawn, then fit feet-to-crown.
        Bounds bounds=new Bounds();bool hasBounds=false;
        foreach(var r in renderers)
        {
            var mesh=new Mesh();r.BakeMesh(mesh);
            foreach(var vertex in mesh.vertices){var point=r.transform.TransformPoint(vertex);if(!hasBounds){bounds=new Bounds(point,Vector3.zero);hasBounds=true;}else bounds.Encapsulate(point);}
            Destroy(mesh);
        }
        float scale=height/bounds.size.y;model.transform.localScale*=scale;
        model.transform.localPosition-=Vector3.up*(bounds.min.y-pose.position.y)*scale;
        if(definition!=null)model.transform.localScale=Vector3.Scale(model.transform.localScale,definition.VisualScale);
        var loadout=definition!=null?WorldSession.Instance.Progression.Data.Loadout:null;
        // Player: Hero Forge loadout colours. NPCs: role sets the body colour, the archetype (if any) sets the joints accent.
        // A Sidekick suit recolours its colour map with the same two roles: one shared material per (suit, primary, secondary).
        var enemyLook=npc!=null?VisualPreset.LookFor(npc.Archetype):null;   // null unless an active VisualPreset lists this archetype
        var accent=enemyLook!=null&&enemyLook.OverrideAccent?enemyLook.Accent:npc!=null&&npc.Archetype!=null?npc.Archetype.Accent:CityColor.Metal;
        var body=npc==null?CityColor.Blue:npc.Role==NpcRole.Civilian?CityColor.Amber:npc.Role==NpcRole.Cop?CityColor.Teal:CityColor.Red;
        var primary=loadout!=null?loadout.Primary:body;var secondary=loadout!=null?loadout.Secondary:accent;
        // Fit the canonical legacy body above; outfit bounds cannot change capsule, height or eye position.
        if(definition!=null&&suit!=null)
        {
            var assembler=HeroAppearanceRenderer.Install(model,definition,CityMaterials.Current,false);
            assembler.Apply(WorldSession.Instance.Progression.Appearance(definition));
        }
        foreach(var r in renderers)
        {
            if(definition!=null&&suit!=null){r.updateWhenOffscreen=true;continue;}
            var mats=r.sharedMaterials;
            for(int i=0;i<mats.Length;i++)
            {
                if(suit!=null)
                {
                    // Only the authored colour-map slot belongs to the suit. Keep Sidekick's other materials intact.
                    if(mats[i]==suit.Source)mats[i]=CityMaterials.Suit(suit,primary,secondary);
                }
                else mats[i]=CityMaterials.Get(r.name.Contains("Joints")?secondary:primary);
            }
            r.sharedMaterials=mats;r.updateWhenOffscreen=true;
        }
        var presentation=owner.AddComponent<HumanoidPresentation>();presentation.hero=hero;presentation.npc=npc;presentation.Tuning=tuning;presentation.Animator=animator;presentation.PoseRoot=pose;
        presentation.ReferenceMeshHeight=bounds.size.y;presentation.ModelScale=scale;presentation.VisualRoot=squash;
        // Silhouette: scale the visual root about the feet (the fit above is unchanged). CityNpc.Spawn scales the collider/agent to match.
        if(npc!=null&&npc.Archetype!=null)squash.localScale=enemyLook!=null?Vector3.Scale(Vector3.one*npc.Archetype.VisualScale,enemyLook.Silhouette):Vector3.one*npc.Archetype.VisualScale;
        for(int i=0;i<(int)HumanBodyBones.LastBone;i++){var bone=animator.GetBoneTransform((HumanBodyBones)i);if(bone!=null)presentation.neutral[bone]=bone.localRotation;}
        presentation.neutralHipsPosition=animator.GetBoneTransform(HumanBodyBones.Hips).localPosition;
        animator.runtimeAnimatorController=tuning.Controller;animator.applyRootMotion=false;animator.cullingMode=AnimatorCullingMode.AlwaysAnimate;animator.enabled=true;
        presentation.phase=(owner.GetEntityId().GetHashCode()%1000)*.013f;
        presentation.lastActiveTime=Time.time;
        if(hero!=null)
        {
            hero.PunchWindupSeconds=tuning.PunchWindup;hero.KickWindupSeconds=tuning.KickWindup;
            hero.ComboKickWindupSeconds=tuning.MarteloWindup;
            hero.PunchStarted+=presentation.Punch;hero.Jumped+=presentation.Jump;hero.Landed+=presentation.Land;
            hero.ClimbReleased+=presentation.ClimbRelease;
            hero.BackflipStarted+=presentation.Backflip;hero.HurricaneKickStarted+=presentation.HurricaneKick;
            hero.MarteloKickStarted+=presentation.MarteloKick;
            var procedural=owner.AddComponent<ProceduralHeroAnimation>();procedural.HumanoidSquashOnly=true;
            procedural.Initialize(hero,squash,null,Resources.Load<ProceduralAnimationTuning>("ProceduralAnimationTuning"));
        }
        if(npc!=null){npc.Damaged+=presentation.Damage;npc.Attacked+=presentation.Attack;npc.AttackWindupStarted+=presentation.AttackWindup;npc.AttackCanceled+=presentation.AttackCanceled;}
        presentation.Change("Locomotion",true);
        presentation.Rigging=animator.GetComponent<HumanoidRigging>();
        if(presentation.Rigging!=null)presentation.Rigging.Initialize(presentation,hero,npc);
        return presentation;
    }
    void OnDisable(){if(Rigging!=null)Rigging.SetNear(false);}
    void OnEnable(){if(Rigging!=null)Rigging.SetNear(true);}
    void OnDestroy()
    {
        if(world!=null){world.PlayerDamaged-=Damage;world.PlayerRespawned-=Revive;}
        if(powers!=null)powers.Activated-=PowerActivated;
        if(hero!=null){hero.PunchStarted-=Punch;hero.Jumped-=Jump;hero.Landed-=Land;hero.ClimbReleased-=ClimbRelease;hero.BackflipStarted-=Backflip;hero.HurricaneKickStarted-=HurricaneKick;hero.MarteloKickStarted-=MarteloKick;}
        if(npc!=null){npc.Damaged-=Damage;npc.Attacked-=Attack;npc.AttackWindupStarted-=AttackWindup;npc.AttackCanceled-=AttackCanceled;}
    }
    void Start()
    {
        if(hero==null)return;world=WorldSession.Instance;powers=GetComponent<PowerUser>();
        world.PlayerDamaged+=Damage;world.PlayerRespawned+=Revive;powers.Activated+=PowerActivated;
    }
    void PowerActivated(PowerDefinition definition){lastActiveTime=Time.time;if(State=="Taunt")actionUntil=0;if(definition.CastingPresentation)Cast();}
    void Change(string state,bool immediate=false,float offset=0)
    {
        if(State==state&&!immediate)return;State=state;
        if(immediate)Animator.Play(state,0,offset);else Animator.CrossFadeInFixedTime(state,Tuning.TransitionSeconds,0,offset);
    }
    void Action(string state,AnimationClip clip,float speed=1,float start=0,bool immediate=false)
    {
        if(dead)return;Animator.SetFloat("ActionRate",speed);actionUntil=Time.time+Mathf.Max(0,clip.length-start)/speed;
        State=null; // Repeated casts / cop shots restart even if the previous clip is still active.
        // Normalized clip offset is independent of playback multiplier; fixed-time offsets are not.
        Change(state,immediate,immediate?start/clip.length:start/speed);
    }
    /// New primary weapons reuse Punch while fitting its existing impact marker to their committed windup.
    /// This changes only presentation playback, never the physics root or the universal melee event contract.
    public void FitPrimaryPunch(float windup)
    {
        if(dead||hero==null||Tuning.Punch==null)return;
        lastActiveTime=Time.time;punchMarkerPending=true;
        float rate=Mathf.Max(.01f,(Tuning.PunchImpactSeconds-Tuning.PunchStartSeconds)/Mathf.Max(.03f,windup));
        Action("Punch",Tuning.Punch,rate,Tuning.PunchStartSeconds,true);
    }
    void Punch(){lastActiveTime=Time.time;punchMarkerPending=true;Action("Punch",Tuning.Punch,Tuning.PunchPlayback,Tuning.PunchStartSeconds,true);}
    void Jump()
    {
        lastActiveTime=Time.time;
        if(hero!=null&&hero.LastJumpWasAir&&Tuning.RunningForwardFlip!=null)
        {DoubleJumpCount++;Action("Double Jump",Tuning.RunningForwardFlip,Tuning.DoubleJumpFlipPlayback,0,true);}
        else Action("Jump",Tuning.Jump,Tuning.JumpPlayback);
    }
    // The backflip clip is fitted to the dash window exactly, so the two cannot drift apart.
    float BackflipRate=>Mathf.Max(.01f,(Tuning.Backflip.length-Tuning.BackflipStartSeconds)/Mathf.Max(.01f,HeroAbilityTuning.BackflipSeconds));
    void Backflip(){lastActiveTime=Time.time;Action("Backflip",Tuning.Backflip,BackflipRate,Tuning.BackflipStartSeconds,true);}
    void HurricaneKick(){lastActiveTime=Time.time;marteloMarkerPending=false;kickMarkerPending=true;Action("Hurricane Kick",Tuning.HurricaneKick,Tuning.KickPlayback,Tuning.KickStartSeconds,true);}
    void MarteloKick(){lastActiveTime=Time.time;kickMarkerPending=false;marteloMarkerPending=true;Action("Martelo Kick",Tuning.MarteloKick,Tuning.MarteloPlayback,Tuning.MarteloStartSeconds,true);}
    void ClimbRelease()
    {
        ClimbReleaseCount++;lastActiveTime=Time.time;
        if(Tuning.JumpingDown!=null)Action("Jump Down",Tuning.JumpingDown,Tuning.JumpDownPlayback,1.5f,true);
    }
    void Land(float impact)
    {
        // A backflip owns the pose through its own landing; the shared Land clip is not layered over it.
        if(State=="Backflip"&&Time.time<actionUntil)return;
        if(State=="Double Jump"||State=="Jump Down")actionUntil=0;
        var landing=Resources.Load<ProceduralAnimationTuning>("ProceduralAnimationTuning");
        if(landing!=null&&landing.FullLanding(impact,hero.LastLandingDrop))Action("Land",Tuning.Land,Tuning.LandPlayback);
    }
    public void Cast(){lastActiveTime=Time.time;Action("Cast",Tuning.Cast,Tuning.CastPlayback);}
    void HitReaction(bool strong)
    {
        var clip=strong?Tuning.ShovedSpin:Tuning.HeadHit;
        if(clip==null){Action("Hit",Tuning.Hit,Tuning.HitPlayback,0,true);return;}
        Action(strong?"Shoved Spin":"Head Hit",clip,strong?Tuning.ShovedSpinPlayback:Tuning.HitPlayback,0,true);
    }
    public void Damage(bool lethal)
    {
        if(dead)return;
        if(lethal){punchMarkerPending=false;kickMarkerPending=marteloMarkerPending=false;attackMarkerPending=false;deferredHit=false;Action("Death",Tuning.Death,Tuning.ActionPlayback,0,true);dead=true;DeathCount++;}
        else
        {
            bool strong=npc!=null&&npc.LastImpactImpulse>=1000f;
            // A light player hit must not erase an explicit move or its clip impact marker.
            // Gameplay damage still lands; only this brief presentation reaction is skipped.
            bool playerAction=hero!=null&&Time.time<actionUntil&&
                (State=="Backflip"||State=="Hurricane Kick"||State=="Martelo Kick"||State=="Double Jump");
            if(!playerAction)
            {
                if(punchMarkerPending||attackMarkerPending){deferredHit=true;deferredStrongHit=strong;}
                else HitReaction(strong);
            }
            HitCount++;
        }
    }
    public void Revive(){dead=false;punchMarkerPending=false;kickMarkerPending=marteloMarkerPending=false;deferredHit=false;actionUntil=0;lastActiveTime=Time.time;Change("Locomotion",true);}
    bool Ranged=>npc!=null&&(npc.Archetype!=null?npc.Archetype.Kind==AttackKind.Ranged:npc.Role==NpcRole.Cop);
    // Telegraphed NPC attack: the clip starts at WINDUP START and its playback is fitted so the clip's impact marker lands
    // exactly at release (same fitted-playback pattern as the Backflip). Rusher=Punch, Gunner=Shoot, Brute=Hurricane Kick.
    void AttackWindup()
    {
        if(dead||npc==null||npc.Archetype==null)return;
        var t=Tuning;
        switch(npc.Archetype.Kind)
        {
            case AttackKind.Ranged:FitAttack("Shoot",t.Shoot,t.ShootStartSeconds,t.ShootImpactSeconds,t.ShootEndSeconds,t.ShootPlayback);break;
            case AttackKind.Slam:FitAttack("Hurricane Kick",t.HurricaneKick,t.SlamStartSeconds,t.KickImpactSeconds,t.HurricaneKick.length,t.KickPlayback);break;
            default:FitAttack("Punch",t.Punch,t.EnemyPunchStartSeconds,t.PunchImpactSeconds,t.Punch.length,t.PunchPlayback);break;
        }
    }
    void FitAttack(string state,AnimationClip clip,float start,float impact,float end,float followRate)
    {
        float windup=Mathf.Max(.01f,bossWindupOverride>0f?bossWindupOverride:npc.WindupSeconds);
        AttackFittedRate=Mathf.Max(.01f,(impact-start)/windup);
        attackClip=clip;attackImpactSeconds=impact;attackEndSeconds=Mathf.Max(impact,end);attackFollowRate=Mathf.Max(.01f,followRate);
        Action(state,clip,AttackFittedRate,start,true);AttackState=attackMarkerState=state;attackMarkerPending=true;
        // Hold the gesture through release; Attack() then plays the follow-through at the clip's normal playback.
        actionUntil=Time.time+windup+(attackEndSeconds-impact)/AttackFittedRate;
    }
    void AttackCanceled()
    {
        if(AttackState==null)return;
        attackMarkerPending=false;AttackState=null;if(!dead)actionUntil=0; // Update() returns to locomotion
    }
    // ---- Pulsebreaker miniboss: the same fitted playback, with the boss's own windup and gesture. No new clips.
    /// Plays `state` so the clip's impact marker lands exactly at the boss attack's release.
    public void BossAttack(string state,AnimationClip clip,float start,float impact,float end,float followRate,float windup)
    {
        if(dead||npc==null||clip==null)return;
        bossWindupOverride=Mathf.Max(.01f,windup);
        FitAttack(state,clip,start,impact,end,followRate);
        bossWindupOverride=-1f;
    }
    /// Release: finish the gesture at the clip's normal follow-through playback.
    public void BossAttackRelease(){Attack();}
    /// The boss attack was aborted (freeze, pause, death): return to locomotion without a follow-through.
    public void BossAttackCancel(){AttackCanceled();}

    void Attack()
    {
        if(dead)return;
        if(AttackState!=null&&State==AttackState)
        {
            // Release: the fitted clip has just reached its impact; finish the gesture at normal playback.
            Animator.SetFloat("ActionRate",attackFollowRate);actionUntil=Time.time+(attackEndSeconds-attackImpactSeconds)/attackFollowRate;AttackState=null;
            return;
        }
        // Legacy (no windup was presented): play the gesture at the strike.
        if(!Ranged){Action("Punch",Tuning.Punch,Tuning.PunchPlayback);return;}
        Action("Shoot",Tuning.Shoot,Tuning.ShootPlayback,Tuning.ShootStartSeconds);
        actionUntil=Time.time+Mathf.Max(.01f,Tuning.ShootEndSeconds-Tuning.ShootStartSeconds)/Tuning.ShootPlayback;
    }
    /// NpcLod far tier (this component disabled, Animator stepped manually): keep the locomotion blend at the body's real
    /// speed (route rail or agent) before each manual Animator step, so a far walker never slides in an idle pose.
    public void FarLocomotion()
    {
        if(Animator==null||dead||!Animator.isInitialized)return;
        var v=ReadState().LocalVelocity;MeasuredSpeed=new Vector2(v.x,v.z).magnitude;
        Animator.SetFloat("Speed",MeasuredSpeed);Animator.SetFloat("Blend",LocomotionBlend(MeasuredSpeed));
    }
    float LocomotionBlend(float smooth)=>smooth<Tuning.WalkThreshold?Mathf.InverseLerp(0,Tuning.WalkThreshold,smooth):smooth<Tuning.JogThreshold?1+Mathf.InverseLerp(Tuning.WalkThreshold,Tuning.JogThreshold,smooth):2+Mathf.InverseLerp(Tuning.JogThreshold,Tuning.RunThreshold,smooth);
    public void AnimationImpact(){LastAnimationImpactTime=Time.time;LastAnimationImpactFrame=Time.frameCount;}
    public void KickAnimationImpact(){LastKickAnimationImpactTime=Time.time;LastKickAnimationImpactFrame=Time.frameCount;}
    void Update()
    {
        if(Animator==null)return;
        if(deferredHit&&!punchMarkerPending&&!attackMarkerPending){deferredHit=false;HitReaction(deferredStrongHit);}
        if(hero!=null){hero.PunchWindupSeconds=Tuning.PunchWindup;hero.KickWindupSeconds=Tuning.KickWindup;hero.ComboKickWindupSeconds=Tuning.MarteloWindup;}
        HeroPresentationState state=ReadState();MeasuredSpeed=new Vector2(state.LocalVelocity.x,state.LocalVelocity.z).magnitude;
        Animator.SetFloat("Speed",MeasuredSpeed,Tuning.SpeedDamping,Time.deltaTime);
        float smooth=Animator.GetFloat("Speed");
        float blend=LocomotionBlend(smooth);
        Animator.SetFloat("Blend",blend);
        Animator.SetFloat("GaitRate",1);
        if(dead)return;
        if(state.Climbing&&Tuning.Climbing!=null)
        {
            float climbSpeed=new Vector2(state.LocalVelocity.x,state.LocalVelocity.y).magnitude;
            Animator.SetFloat("ClimbRate",climbSpeed<Tuning.ClimbIdleThreshold?0f:
                Mathf.Clamp(climbSpeed/Tuning.ClimbReferenceSpeed,.5f,2f));
            if(State!="Climb")
            {actionUntil=0;Change("Climb",false,.25f);lastActiveTime=Time.time;}
            return;
        }
        if(State=="Taunt"&&(MeasuredSpeed>.1f||!state.Grounded||Input.anyKey))actionUntil=0;
        if(MeasuredSpeed>.1f||!state.Grounded)lastActiveTime=Time.time;
        if(Time.time>=actionUntil)
        {
            string next=state.Flying?"Fly":!state.Grounded?
                state.LocalVelocity.y<-Tuning.FallingDownSpeed&&Tuning.Falling!=null?"Fall":"Air":
                state.LocalVelocity.z<Tuning.BackThreshold?"Back":
                Ranged&&MeasuredSpeed>.1f?"Armed":"Locomotion";
            Change(next);
            if(hero!=null&&next=="Locomotion"&&Tuning.Taunt!=null&&Time.time-lastActiveTime>Tuning.TauntIdleDelay)
            {Action("Taunt",Tuning.Taunt,1f,0,true);lastActiveTime=Time.time;}
        }
    }
    HeroPresentationState ReadState()
    {
#if UNITY_EDITOR
        if(VerificationState.HasValue)return VerificationState.Value;
#endif
        if(hero!=null)return hero.PresentationState;
        return new HeroPresentationState(npc!=null?transform.InverseTransformDirection(npc.Velocity):Vector3.zero,true,false);
    }
    void LateUpdate()
    {
        if(Animator==null)return;
        if(punchMarkerPending&&Animator.GetCurrentAnimatorStateInfo(0).IsName("Punch")&&Animator.GetCurrentAnimatorStateInfo(0).normalizedTime*Tuning.Punch.length>=Tuning.PunchImpactSeconds)
        {AnimationImpact();punchMarkerPending=false;}
        if(kickMarkerPending&&Animator.GetCurrentAnimatorStateInfo(0).IsName("Hurricane Kick")&&Animator.GetCurrentAnimatorStateInfo(0).normalizedTime*Tuning.HurricaneKick.length>=Tuning.KickImpactSeconds)
        {KickAnimationImpact();kickMarkerPending=false;}
        if(marteloMarkerPending&&Animator.GetCurrentAnimatorStateInfo(0).IsName("Martelo Kick")&&Animator.GetCurrentAnimatorStateInfo(0).normalizedTime*Tuning.MarteloKick.length>=Tuning.MarteloImpactSeconds)
        {LastMarteloAnimationImpactTime=Time.time;LastMarteloAnimationImpactFrame=Time.frameCount;marteloMarkerPending=false;}
        if(attackMarkerPending&&attackClip!=null&&Animator.GetCurrentAnimatorStateInfo(0).IsName(attackMarkerState)&&Animator.GetCurrentAnimatorStateInfo(0).normalizedTime*attackClip.length>=attackImpactSeconds)
        {LastAttackImpactTime=Time.time;LastAttackImpactFrame=Time.frameCount;attackMarkerPending=false;}
        if(FrozenOverlay)return;
        ApplyPose(ReadState(),false,Time.deltaTime);
    }
    // Verification supplies recorded states through this same overlay path.
    public void ApplyPose(HeroPresentationState state,bool panic,float dt)
    {
        var t=Tuning;float response=1-Mathf.Exp(-t.PoseResponse*dt);
        FlightWeight=Mathf.Lerp(FlightWeight,state.Flying&&!dead?1:0,1-Mathf.Exp(-t.FlightBlendResponse*dt));
        float speed=new Vector2(state.LocalVelocity.x,state.LocalVelocity.z).magnitude;
        ForwardFlight=Mathf.Lerp(ForwardFlight,Mathf.Clamp01(speed/t.FlightFullSpeed),response);
        PanicWeight=0;
        float ground=state.Grounded&&!dead?Mathf.Clamp(state.LocalVelocity.z/t.GroundLeanFullSpeed,-1,1)*t.GroundLean:0;
        lean=Mathf.Lerp(lean,ground,response);
        actionYaw=Mathf.LerpAngle(actionYaw,State=="Shoot"&&Time.time<actionUntil?t.ShootVisualYaw:0,response);
        // The ladder take faces opposite its model-forward axis. Rotate only the visual pivot toward
        // the wall's outward normal so the animated chest faces inward; physics/camera remain unchanged.
        if(state.Climbing&&hero!=null&&hero.ClimbNormal.sqrMagnitude>.5f)
        {
            var normal=Vector3.ProjectOnPlane(hero.ClimbNormal,Vector3.up).normalized;
            if(stableClimbNormal.sqrMagnitude<.5f||Vector3.Angle(stableClimbNormal,normal)>3f)stableClimbNormal=normal;
            var target=Quaternion.Inverse(transform.rotation)*Quaternion.LookRotation(stableClimbNormal,Vector3.up);
            climbFacing=Quaternion.Slerp(climbFacing,target,1-Mathf.Exp(-18f*dt));
        }
        else {stableClimbNormal=Vector3.zero;climbFacing=Quaternion.Slerp(climbFacing,Quaternion.identity,response);}
        PoseRoot.localRotation=climbFacing*Quaternion.Euler(Mathf.Lerp(lean,t.FlightPitch*ForwardFlight,FlightWeight),actionYaw,0);
        PoseRoot.localPosition=Vector3.up*(Mathf.Sin(Time.time*t.HoverBobFrequency*Mathf.PI*2)*t.HoverBobAmplitude*FlightWeight*(1-ForwardFlight));
        // Restore/override from a neutral humanoid pose, not last frame's modified pose.
        // Active action clips retain upper-body authority, including aerial punches/casts.
        bool clipActing=Time.time<actionUntil;
        bool acting=clipActing||(Rigging!=null&&Rigging.HoldWeight>.01f);
        var hips=Animator.GetBoneTransform(HumanBodyBones.Hips);
        // These source takes contain baked 0.6-3.9 m hip travel even with applyRootMotion off.
        // Keep the visible body at its physics capsule; retain the clip's joint rotations.
        bool inPlace=State=="Double Jump"||State=="Climb"||State=="Fall"||State=="Jump Down"||
            State=="Shoved Spin"||State=="Hurricane Kick"||State=="Martelo Kick";
        hips.localPosition=inPlace?neutralHipsPosition:Vector3.Lerp(hips.localPosition,neutralHipsPosition,FlightWeight);
        foreach(var item in neutral)
        {
            bool upper=acting&&(item.Key.IsChildOf(Animator.GetBoneTransform(HumanBodyBones.Spine))||item.Key==Animator.GetBoneTransform(HumanBodyBones.Spine));
            item.Key.localRotation=Quaternion.Slerp(item.Key.localRotation,item.Value,upper?0:FlightWeight);
        }
        for(int side=-1;side<=1;side+=2)
        {
            var upper=Bone(side,HumanBodyBones.LeftUpperArm,HumanBodyBones.RightUpperArm);
            var lower=Bone(side,HumanBodyBones.LeftLowerArm,HumanBodyBones.RightLowerArm);
            var hand=Bone(side,HumanBodyBones.LeftHand,HumanBodyBones.RightHand);
            Vector3 hover=new Vector3(side*t.HoverArmOut,-1,t.HoverArmForward);
            Vector3 forward=new Vector3(side*t.FlightArmSpread,1,0);
            float armWeight=acting?0:FlightWeight;
            Aim(upper,lower,Vector3.Lerp(hover,forward,ForwardFlight),armWeight);
            Aim(lower,hand,Vector3.Lerp(new Vector3(side*t.HoverArmOut,-1,t.HoverElbowForward),forward,ForwardFlight),armWeight);
            var leg=Bone(side,HumanBodyBones.LeftLowerLeg,HumanBodyBones.RightLowerLeg);
            var thigh=Bone(side,HumanBodyBones.LeftUpperLeg,HumanBodyBones.RightUpperLeg);
            var foot=Bone(side,HumanBodyBones.LeftFoot,HumanBodyBones.RightFoot);
            Aim(thigh,leg,Vector3.down,FlightWeight*ForwardFlight);
            Aim(leg,foot,Vector3.down,FlightWeight*ForwardFlight);
            leg.localRotation*=Quaternion.Euler(t.HoverKneeBend*(1-ForwardFlight)*FlightWeight,0,0);
        }
        var head=Animator.GetBoneTransform(HumanBodyBones.Head);
        if(!clipActing)head.localRotation*=Quaternion.Euler(-t.FlightHeadLift*ForwardFlight*FlightWeight*(1-Mathf.Clamp01(Rigging!=null?Rigging.LookWeight/Mathf.Max(.01f,t.LookWeight):0)),0,0);
    }
    Transform Bone(int side,HumanBodyBones left,HumanBodyBones right)=>Animator.GetBoneTransform(side<0?left:right);
    void Aim(Transform bone,Transform child,Vector3 localDirection,float weight)
    {
        if(weight<=0)return;Quaternion desired=Quaternion.FromToRotation(child.position-bone.position,PoseRoot.TransformDirection(localDirection))*bone.rotation;
        bone.rotation=Quaternion.Slerp(bone.rotation,desired,weight);
    }
}
