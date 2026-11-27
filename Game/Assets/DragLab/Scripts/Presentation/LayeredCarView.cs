using System;
using System.Collections.Generic;
using UnityEngine;
using DragLab.Domain;
using DragLab.Data;
using DragLab.Domain.Mechanics;

namespace DragLab.Presentation
{
    // Manifest coordinates have an upper-left origin; Unity uses y-up units.
    public sealed class LayeredCarView : MonoBehaviour
    {
        const float PixelsPerUnit = 200;
        struct WheelBinding { public Transform transform; public bool front; }
        struct GeometryBinding { public Transform transform; public SpriteRenderer renderer; public string id; public Vector3 position, scale; }
        readonly List<GeometryBinding> geometry = new List<GeometryBinding>();
        float nominalRadiusM, artworkRadius;
        TireSmokeView smoke;
        Vector3 frontWheel,rearWheel;
        DriveType drive;
        public int SlipParticleCount=>smoke==null?0:smoke.ActiveCount;
        public int FrontSmokeEmitted=>smoke==null?0:smoke.FrontEmitted;
        public int RearSmokeEmitted=>smoke==null?0:smoke.RearEmitted;
        public float TireSizeScale { get; private set; } = 1;
        public float ContactHeight => artworkRadius-(frontWheel.y+rearWheel.y)*.5f;
        public float FrontTireSizeScale {get;private set;}=1;public float RearTireSizeScale {get;private set;}=1;
        readonly List<WheelBinding> rotating = new List<WheelBinding>();
        readonly List<SpriteRenderer> paintLayers = new List<SpriteRenderer>();
        [Serializable] class Manifest { public CanvasInfo canvas; public AnchorSet anchors; public Layer[] layers; }
        [Serializable] class CanvasInfo { public int width; public int height; }
        [Serializable] class AnchorSet { public Anchor frontWheel; public Anchor rearWheel; }
        [Serializable] class Anchor { public float x; public float y; public float radius; }
        [Serializable] class Layer { public string id; public string file; public int z; public Placement placement; public bool rotateWithWheel; }
        [Serializable] class Placement { public string mode; public string anchor; public float x; public float y; public float[] offset; public float scale = 1; public float[] pivotNormalized; }

        // Polled on the Unity thread. Unity owns resource loading and object
        // integration. A completed request keeps the exact layer sprites alive
        // until the caller has attached them to its own presentation.
        internal sealed class PreviewArtLoad
        {
            readonly string artId,root;
            ResourceRequest manifestRequest;
            Manifest manifest;
            ResourceRequest[] sprites;

            internal PreviewArtLoad(string artId)
            {
                this.artId=artId;
                root="Sprites/Vehicles/"+artId+"/";
                manifestRequest=Resources.LoadAsync<TextAsset>(root+"car-sprite");
            }

            internal bool Ready(bool loadSprites)
            {
                if(manifestRequest!=null)
                {
                    if(!manifestRequest.isDone)return false;
                    if(!loadSprites)return true;
                    manifest=ReadManifest(artId,manifestRequest.asset as TextAsset);
                    manifestRequest=null;
                    sprites=new ResourceRequest[manifest.layers.Length];
                    for(int i=0;i<sprites.Length;i++)
                        sprites[i]=Resources.LoadAsync<Sprite>(LayerPath(root,manifest.layers[i]));
                }
                foreach(var sprite in sprites)if(!sprite.isDone)return false;
                return true;
            }

            internal void Build(LayeredCarView view, CarVisualSetup setup, Color paint)
            {
                view.BuildLayers(manifest,index=>sprites[index].asset as Sprite,paint,0,false,setup.NominalWheelRadiusM);
                view.ApplySetup(setup);
            }
        }

        public void Build(VehicleSpec spec, Color paint, int laneOrder = 0, bool includeSlipEffects = true)
            => BuildArt(VehicleArt.Resolve(spec), paint, laneOrder, includeSlipEffects, spec.wheelRadiusM);

        public void Build(string artId, Color paint, int laneOrder = 0, bool includeSlipEffects = true)
        {
            float nominal=0;
            foreach(var definition in Resources.LoadAll<VehicleDefinition>("Data/Vehicles"))
                if(definition.spec.artId==artId){nominal=definition.spec.wheelRadiusM;break;}
            BuildArt(artId,paint,laneOrder,includeSlipEffects,nominal);
        }

        static string LayerPath(string root,Layer layer)=>root+System.IO.Path.GetFileNameWithoutExtension(layer.file);

        static Manifest ReadManifest(string artId,TextAsset json)
        {
            if(json==null)throw new InvalidOperationException("Missing car manifest: "+artId);
            return JsonUtility.FromJson<Manifest>(json.text);
        }

        void BuildArt(string artId,Color paint,int laneOrder,bool includeSlipEffects,float nominal)
        {
            string root="Sprites/Vehicles/"+artId+"/";
            var manifest=ReadManifest(artId,Resources.Load<TextAsset>(root+"car-sprite"));
            BuildLayers(manifest,index=>Resources.Load<Sprite>(LayerPath(root,manifest.layers[index])),paint,laneOrder,includeSlipEffects,nominal);
        }

        void BuildLayers(Manifest manifest,Func<int,Sprite> load,Color paint,int laneOrder,bool includeSlipEffects,float nominal)
        {
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                var child = transform.GetChild(i).gameObject;
                child.SetActive(false);
                child.transform.SetParent(null);
                if (Application.isPlaying) Destroy(child); else DestroyImmediate(child);
            }
            rotating.Clear(); paintLayers.Clear(); geometry.Clear(); TireSizeScale = 1;
            nominalRadiusM=nominal;
            artworkRadius = manifest.anchors.rearWheel.radius / PixelsPerUnit;
            frontWheel=new Vector3((manifest.anchors.frontWheel.x-manifest.canvas.width*.5f)/PixelsPerUnit,(manifest.canvas.height*.5f-manifest.anchors.frontWheel.y)/PixelsPerUnit,0);
            rearWheel=new Vector3((manifest.anchors.rearWheel.x-manifest.canvas.width*.5f)/PixelsPerUnit,(manifest.canvas.height*.5f-manifest.anchors.rearWheel.y)/PixelsPerUnit,0);
            for(int i=0;i<manifest.layers.Length;i++)
            {
                var layer=manifest.layers[i];
                var obj = new GameObject(layer.id);
                obj.transform.SetParent(transform, false);
                var renderer = obj.AddComponent<SpriteRenderer>();
                renderer.sharedMaterial = RenderMaterials.Sprite;
                renderer.sprite = load(i);
                if (renderer.sprite == null) throw new InvalidOperationException("Sprite must import as Single: " + layer.file);
                renderer.sortingOrder = laneOrder + layer.z;
                if (layer.placement.mode == "anchor")
                {
                    var a = layer.placement.anchor == "frontWheel" ? manifest.anchors.frontWheel : manifest.anchors.rearWheel;
                    var offset = layer.placement.offset;
                    obj.transform.localPosition = new Vector3((a.x + offset[0] - manifest.canvas.width * .5f) / PixelsPerUnit,
                        (manifest.canvas.height * .5f - a.y - offset[1]) / PixelsPerUnit, 0);
                    obj.transform.localScale = Vector3.one * layer.placement.scale;
                    if (layer.rotateWithWheel) rotating.Add(new WheelBinding { transform = obj.transform, front = layer.id.StartsWith("front-") });
                }
                else obj.transform.localPosition = new Vector3(layer.placement.x / PixelsPerUnit, -layer.placement.y / PixelsPerUnit, 0);
                geometry.Add(new GeometryBinding { transform = obj.transform, renderer = renderer, id = layer.id, position = obj.transform.localPosition, scale = obj.transform.localScale });
                if (layer.id == "body-paint") { paintLayers.Add(renderer); renderer.color = paint; }
            }
            smoke = null;
            if (!includeSlipEffects) return;
            var smokeObject=new GameObject("Contact tire smoke");smokeObject.transform.SetParent(transform,false);
            smoke=smokeObject.AddComponent<TireSmokeView>();
            int smokeOrder=laneOrder;foreach(var layer in manifest.layers)smokeOrder=Mathf.Max(smokeOrder,laneOrder+layer.z+1);
            smoke.Initialize(smokeOrder);UpdateSmokeContacts();
        }

        // Geometry follows the same resolved hardware/tune as physics, including draft previews.
        // Scale from immutable authored transforms, never from the previous frame.
        public void ApplySetup(VehicleSpec spec, Tune tune)
            => ApplySetup(CarVisualSetup.Capture(spec, tune));

        internal void ApplySetup(CarVisualSetup setup)
        {
            drive=setup.Drive;
            if (nominalRadiusM <= 0) nominalRadiusM = setup.NominalWheelRadiusM;
            FrontTireSizeScale=(float)(setup.NominalWheelRadiusM*setup.FrontDiameterMultiplier/nominalRadiusM);
            RearTireSizeScale=(float)(setup.NominalWheelRadiusM*setup.RearDiameterMultiplier/nominalRadiusM);
            TireSizeScale=(FrontTireSizeScale+RearTireSizeScale)*.5f;
            if (float.IsNaN(TireSizeScale) || float.IsInfinity(TireSizeScale) || TireSizeScale <= 0) TireSizeScale = 1;
            float frontLift=artworkRadius*(FrontTireSizeScale-1),rearLift=artworkRadius*(RearTireSizeScale-1);
            foreach (var part in geometry) {
                bool wheel = part.id.EndsWith("-wheel", StringComparison.Ordinal);
                bool brake = part.id.EndsWith("-rotor", StringComparison.Ordinal) || part.id.EndsWith("-caliper", StringComparison.Ordinal);
                bool front=part.id.StartsWith("front-",StringComparison.Ordinal);float localScale=front?FrontTireSizeScale:RearTireSizeScale;
                part.transform.localScale=wheel?part.scale*localScale:part.scale;
                float fraction=Mathf.Clamp01((part.position.x-frontWheel.x)/(rearWheel.x-frontWheel.x));float lift=wheel||brake?(front?frontLift:rearLift):Mathf.Lerp(frontLift,rearLift,fraction);
                if(!wheel&&!brake&&part.id!="shadow")part.transform.localRotation=Quaternion.Euler(0,0,Mathf.Atan((rearLift-frontLift)/(rearWheel.x-frontWheel.x))*Mathf.Rad2Deg);
                // Each axle retains ground contact; the body follows the staggered ride height.
                part.transform.localPosition = part.position + (part.id == "shadow" ? Vector3.zero : Vector3.up * lift);
                part.renderer.enabled = wheel ? setup.ShowWheels : brake ? setup.ShowBrakes : part.id == "shadow" || setup.ShowBody;
            }
            UpdateSmokeContacts();
        }
        void UpdateSmokeContacts(){if(smoke!=null){smoke.SetContacts(frontWheel-Vector3.up*artworkRadius,rearWheel-Vector3.up*artworkRadius);}}
        public void ClearSlipEffects(){if(smoke!=null)smoke.Clear();}

        public void SetPaint(Color color) { foreach (var layer in paintLayers) layer.color = color; }
        public void Animate(CarState state, bool effectsActive=true, bool acousticSlip=false)
        {
            foreach (var part in rotating)
                part.transform.localRotation = Quaternion.Euler(0, 0, -(float)((part.front ? state.frontWheelAngleDegrees : state.rearWheelAngleDegrees) % 360));
            // Calipers are deliberately absent from rotating: they follow the car only.
            if(smoke!=null&&effectsActive)smoke.Step(state,RuntimeEntropy.Capture?1f/60f:Time.unscaledDeltaTime,acousticSlip,drive);
        }
    }
}
