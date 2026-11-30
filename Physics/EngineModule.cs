using System;
using System.Collections.Generic;
using SFS.Builds;
using SFS.Translations;
using SFS.UI;
using SFS.Variables;
using SFS.World;
using Sirenix.OdinInspector;
using UnityEngine;

namespace SFS.Parts.Modules 
{
    public partial class EngineModule : ThrustBase, I_NewPartModule, Rocket.INJ_IsPlayer, Rocket.INJ_Physics, Rocket.INJ_Throttle, Rocket.INJ_TurnAxisTorque, Rocket.INJ_Location
    {
        [BoxGroup("Ref", false), SuffixLabel("t"), LabelText("Engine Mass (Scaled)")] public float oldMass = float.NaN;
        //
        [BoxGroup("Ref", false), SuffixLabel("t")] public Composed_Float thrust;
        [BoxGroup("Ref", false)] public Composed_Vector2 thrustNormal = new Composed_Vector2(Vector2.up);
        //
        [BoxGroup("Ref", false)] public Composed_Float ISP;
        [BoxGroup("Ref", false)] public Composed_Vector2 thrustPosition = new Composed_Vector2(Vector2.zero);
        [BoxGroup("Ref", false), Required] public FlowModule source;
        //
        [BoxGroup("Ref", false)] public bool hasGimbal = true;
        [BoxGroup("Ref", false), ShowIf("hasGimbal")] public Bool_Reference gimbalOn;
        [BoxGroup("Ref", false), ShowIf("hasGimbal")] public MoveModule gimbal;
        //
        [BoxGroup("State", false)] public Bool_Reference engineOn;
        [BoxGroup("State", false)] public Float_Reference throttle_Out;
        //
        [BoxGroup("Vacuum", false)] public bool isVacuum;
        public const double vacuumMaxPressure = 0.25; // bar (surface = 1); vacuum engines can't ignite where ambient pressure is above this
        // Parts from saves without this variable keep the default (true); newly placed parts get false
        public const string AtmosphereOverrideVariable = "legacy_forceSL";
        // Heat
        [Space, Space]
        public Bool_Reference heatOn;


        // ThrustBase (engine values already match the base format 1:1)
        public override float ThrustAmount => thrust.Value;
        public override Vector2 ThrustNormal => thrustNormal.Value.normalized;
        public override Vector2 ThrustPosition => thrustPosition.Value;
        public override float Isp => ISP.Value * (float)Base.worldBase.settings.difficulty.IspMultiplier;
        public override bool HeatOn => heatOn.Value;
        public override Float_Reference ThrottleOut => throttle_Out;
        public override Bool_Reference On => engineOn;


        // Data Injection
        public Location Location { get; set; }
        public bool IsPlayer { get; set; }
        public Rigidbody2D Rb2d { get; set; }
        //
        readonly Float_Local throttle_Input = new Float_Local();
        readonly Float_Local turnAxis_Input = new Float_Local();
        VariableList<bool>.Variable atmosphereOverride;
        float Rocket.INJ_Throttle.Throttle { set => throttle_Input.Value = value; }
        float Rocket.INJ_TurnAxisTorque.TurnAxis { set => turnAxis_Input.Value = value; }

        partial void Check(ref Vector2 force);

        
        // Get
        I_MsgLogger Logger => IsPlayer ? (I_MsgLogger)MsgDrawer.main : new MsgNone();
        bool HasFuel(I_MsgLogger logger) => source.CanFlow(logger);
        bool BlockedByAtmosphere => isVacuum && atmosphereOverride?.Value != true && !Location.planet.CanUseVacuumEngines(Location.Height);


        // Description
        public void Draw(List<EngineModule> modules, StatsMenu drawer, PartDrawSettings settings)
        {
            drawer.DrawStat(50, thrust.Value.ToThrustString());
            drawer.DrawStat(40, (ISP.Value * (float)Base.worldBase.settings.difficulty.IspMultiplier).ToEfficiencyString());
            drawer.DrawStat(35, Loc.main.Engine_Type.Inject(isVacuum ? Loc.main.Vacuum_Engine : Loc.main.Ground_Engine, "type"));
            
            if (settings.build || settings.game)
            {
                drawer.DrawToggle(0, () => Loc.main.Engine_On_Label, ToggleEngineOn, () => engineOn.Value, update => engineOn.OnChange += update, update => engineOn.OnChange -= update);
                
                if (hasGimbal)
                    drawer.DrawToggle(0, () => Loc.main.Gimbal_On_Label, ToggleGimbal, () => gimbalOn.Value, update => gimbalOn.OnChange += update, update => gimbalOn.OnChange -= update);
                
                void ToggleEngineOn()
                {
                    Undo.main.RecordStatChangeStep(modules, () =>
                    {
                        bool on = !engineOn.Value;
                        foreach (EngineModule module in modules)
                            module.engineOn.Value = on;
                    });
                }
                
                void ToggleGimbal()
                {
                    Undo.main.RecordStatChangeStep(modules, () =>
                    {
                        bool on = !gimbalOn.Value;
                        foreach (EngineModule module in modules)
                            if (hasGimbal)
                                module.gimbalOn.Value = on;
                    });
                }
            }
        }

        void Awake()
        {
            RegisterAtmosphereOverride();

            if (float.IsNaN(oldMass) || Base.worldBase == null)
                return;
            
            double massMultiplier = Base.worldBase.insideWorld.Value? Base.worldBase.settings.difficulty.EngineMassMultiplier : 1;
            GetComponent<VariablesModule>().doubleVariables.SetValue("mass", oldMass * massMultiplier, (true, false));
        }
        // Runs before the save is applied, so saves without the variable keep the legacy default
        void RegisterAtmosphereOverride()
        {
            Part part = GetComponentInParent<Part>();
            if (!isVacuum || part == null || part.variablesModule == null)
                return;

            BoolVariableList variables = part.variablesModule.boolVariables;
            if (!variables.Has(AtmosphereOverrideVariable))
                variables.SetValue(AtmosphereOverrideVariable, true, (true, true));

            atmosphereOverride = variables.GetVariable(AtmosphereOverrideVariable);
        }
        void I_NewPartModule.OnNewPart()
        {
            if (atmosphereOverride != null)
                atmosphereOverride.Value = false;
        }
        void Start()
        {
            if (HomeManager.main != null)
            {
                enabled = false;
                return;
            }
            
            source.onStateChange += CheckOutOfFuel;
            
            thrust.OnChange += RecalculateMassFlow;
            ISP.OnChange += RecalculateMassFlow;
            throttle_Out.OnChange += RecalculateMassFlow;
            
            throttle_Out.OnChange += UpdateApplyPhysics;
            
            
            // Stops bp edit cheating
            if (GameManager.main != null)
                CheckOutOfFuel();
            
            
            engineOn.OnChange += RecalculateEngineThrottle;
            throttle_Input.OnChange += RecalculateEngineThrottle;

            if (hasGimbal)
            {
                throttle_Out.OnChange += RecalculateGimbal;
                turnAxis_Input.OnChange += RecalculateGimbal;
            }
        }
        
        
        // On Change
        void RecalculateMassFlow()
        {
            float multiplier = transform.TransformVector(thrustNormal.Value).magnitude;
            source.SetMassFlow(thrust.Value * multiplier * throttle_Out.Value / Isp);
        }
        void CheckOutOfFuel()
        {
            if (engineOn.Value && !HasFuel(Logger))
                engineOn.Value = false;
        }
        void RecalculateEngineThrottle()
        {
            throttle_Out.Value = engineOn.Value ? throttle_Input.Value : 0;
        }
        void RecalculateGimbal()
        {
            if (hasGimbal && gimbalOn.Value)
            {
                float newValue = throttle_Out.Value > 0 ? turnAxis_Input.Value * transform.RotationDirection() : 0;
                if (Mathf.Abs(gimbal.targetTime.Value - newValue) >= 0.05f)
                {
                    gimbal.targetTime.Value = newValue;
                }
            }
        }

        
        // Applies thrust
        void UpdateApplyPhysics()
        {
            enabled = Rb2d != null && throttle_Out.Value > 0;
        }
        void FixedUpdate()
        {
            if (Rb2d == null)
                return;
            if (engineOn.Value && throttle_Out.Value > 0 && BlockedByAtmosphere)
            {
                engineOn.Value = false;
                if (IsPlayer)
                    Logger.Log(Loc.main.Cannot_Use_Vacuum_Engines_In_Atmosphere);
            }
        }
        public override Vector2 GetThrustForce()
        {
            // Force
            Vector2 force_Local = thrustNormal.Value * (thrust.Value * 9.8f * throttle_Out.Value);
            Vector2 force = Base.worldBase.AllowsCheats? transform.TransformVector(force_Local) : transform.TransformVectorUnscaled(force_Local);

            Check(ref force);
            return force;
        }


        // Functions
        public void ToggleEngine()
        {
            if (engineOn.Value)
                DisableEngine(Logger);
            else
                EnableEngine(Logger);
        }
        void EnableEngine(I_MsgLogger logger)
        {
            if (!HasFuel(logger))
                return;

            if (BlockedByAtmosphere)
            {
                string height = Location.planet.VacuumStartHeight.ToDistanceString(false);
                logger.Log(Loc.main.Cannot_Ignite_Vacuum_Engines_Below.Inject(height, "height"));
                return;
            }
            
            engineOn.Value = true;

            if (throttle_Out.Value == 0)
                logger.Log(Loc.main.Engine_Module_State.InjectField(engineOn.Value.State_ToOnOff(), "state"));
        }
        void DisableEngine(I_MsgLogger logger)
        {
            bool wasAlreadyNotBurning = throttle_Out.Value == 0;
            engineOn.Value = false;

            if (wasAlreadyNotBurning)
                logger.Log(Loc.main.Engine_Module_State.InjectField(engineOn.Value.State_ToOnOff(), "state"));
        }
    }

    [Serializable, InlineProperty]
    public class HeatHitbox
    {
        [Required] public GameObject heatHolder;
        [Required] public GameObject heatHitbox;
        [NonSerialized] public Vector3 originalPosition;
        [NonSerialized] public Vector3 originalScale;
    }
}