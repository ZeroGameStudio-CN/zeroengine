using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using ZeroEngine.EditorUI;

namespace ZeroEngine.Preview.Editor
{
    /// <summary>One UI for registered switches and parameterized candidates. Merely opening it is read-only.</summary>
    public sealed class PreviewControlsPanel : IEditorWorkspacePanel, IEditorWorkspaceFullWidthPanel
    {
        private readonly PreviewController controller;
        private int selected,choice;
        private FeatureGateFilterMode filterMode;
        private bool showClosedList;
        private string selectionId,message,plan,selectedGroupName;
        public PreviewControlsPanel(PreviewController controller):this(controller,null){}
        public PreviewControlsPanel(PreviewController controller,string initialGroup)
        {this.controller=controller??throw new ArgumentNullException(nameof(controller));selectedGroupName=initialGroup;}
        public float RefreshInterval=>.5f;
        public void Activate(EditorWorkspacePanelContext context){}
        public void Deactivate(){}
        public void Dispose(){}
        public void Tick(EditorWorkspacePanelContext context,double timeSinceStartup){}
        public void OnGUI(EditorWorkspacePanelContext context)
        {
            if(controller.Entries.Count==0){EditorGUILayout.HelpBox("没有登记的预览。",MessageType.Info);return;}
            var all=controller.Entries;
            var summary=controller.SummarizeFeatureGates();
            using(EditorUiGUILayout.Section("功能门控总览"))
            {
                EditorGUILayout.LabelField(summary.FormatHeadline(),EditorStyles.wordWrappedLabel);
                var filterLabels=new[]
                {
                    $"全部（含旧预览 {all.Count}）",
                    $"仅默认关闭的新功能 ({summary.ClosedInProductionCount})",
                    $"仅开发中 ({summary.InDevelopmentCount})",
                    $"仅待发布默认关闭 ({summary.DisabledByDefaultCount})",
                    $"仅已发布门控 ({summary.ReleasedCount})",
                    $"仅本次已开启 ({summary.SessionEnabledGateCount})"
                };
                var nextFilter=(FeatureGateFilterMode)EditorGUILayout.Popup("状态筛选",(int)filterMode,filterLabels);
                if(nextFilter!=filterMode)
                {
                    filterMode=nextFilter;
                    if(filterMode!=FeatureGateFilterMode.All)selectedGroupName=null;
                    selected=choice=0;selectionId=message=plan=null;
                }
                if(summary.ClosedInProductionCount>0)
                {
                    using(new EditorGUILayout.HorizontalScope())
                    {
                        showClosedList=EditorGUILayout.Foldout(showClosedList,$"展开默认关闭的新功能清单（{summary.ClosedInProductionCount}）",true);
                        if(GUILayout.Button("复制未开放清单",GUILayout.Width(116)))
                        {
                            EditorGUIUtility.systemCopyBuffer=summary.FormatClosedList();
                            message="已复制默认关闭的新功能清单。";
                        }
                    }
                    if(showClosedList)
                    {
                        foreach(var closedGate in summary.ClosedInProductionGates)
                        {
                            using(new EditorGUILayout.HorizontalScope())
                            {
                                string state=FeatureGateRuntime.IsEnabled(closedGate.Id)?"开":"关";
                                string rootInfo=closedGate.DevelopmentAssetRoots.Count>0?$"｜隔离目录 {closedGate.DevelopmentAssetRoots.Count} 个":string.Empty;
                                EditorGUILayout.LabelField($"[{state}·{FeatureGateInventory.ShortStageLabel(closedGate.Stage)}] {closedGate.Title} ({closedGate.Id}){rootInfo}",EditorStyles.wordWrappedMiniLabel);
                                if(GUILayout.Button("查看",GUILayout.Width(52)))
                                {
                                    filterMode=FeatureGateFilterMode.ClosedInProduction;
                                    selectedGroupName=null;
                                    var closedEntries=FeatureGateInventory.Filter(all,filterMode);
                                    int idx=Enumerable.Range(0,closedEntries.Count).FirstOrDefault(i=>string.Equals(closedEntries[i].Definition.Id,closedGate.Id,StringComparison.OrdinalIgnoreCase));
                                    selected=idx;choice=0;selectionId=null;message=null;plan=null;
                                }
                            }
                        }
                    }
                }
            }
            var filtered=FeatureGateInventory.Filter(all,filterMode);
            if(filtered.Count==0)
            {
                EditorGUILayout.HelpBox("当前筛选条件下没有功能门控。",MessageType.Info);
                if(!string.IsNullOrEmpty(message))EditorGUILayout.HelpBox(message,MessageType.Info);
                return;
            }
            var groups=filtered.Select(e=>e.Definition.Group??string.Empty).Distinct().ToArray();
            int rawGroupIndex=selectedGroupName==null?0:Array.IndexOf(groups,selectedGroupName)+1;
            if(selectedGroupName!=null&&rawGroupIndex<=0){selectedGroupName=null;rawGroupIndex=0;}
            int nextGroupIndex=EditorGUILayout.Popup("预览分组",rawGroupIndex,new[]{"全部分组"}.Concat(groups.Select(g=>string.IsNullOrEmpty(g)?"未分组":g)).ToArray());
            string nextGroup=nextGroupIndex==0?null:groups[nextGroupIndex-1];
            if(nextGroup!=selectedGroupName){selectedGroupName=nextGroup;selected=choice=0;selectionId=message=plan=null;}
            var entries=filtered.Where(e=>selectedGroupName==null||e.Definition.Group==selectedGroupName).ToArray();
            if(entries.Length==0){EditorGUILayout.HelpBox("当前分组没有预览功能。",MessageType.Info);return;}
            selected=Mathf.Clamp(selected,0,entries.Length-1);
            EditorGUILayout.LabelField("分组与筛选仅用于查看与定位；组内功能独立启停，不会改变正式开放状态。",EditorStyles.wordWrappedMiniLabel);
            int next=EditorGUILayout.Popup("预览功能",selected,entries.Select(FeatureGateInventory.FormatEntryLabel).ToArray());
            if(next!=selected){selected=next;choice=0;selectionId=null;message=null;plan=null;}
            var entry=entries[selected];var definition=entry.Definition;
            EditorGUILayout.LabelField(definition.Rule,EditorStyles.wordWrappedMiniLabel);
            if(FeatureGateRuntime.TryGet(definition.Id,out var gate))
            {
                EditorGUILayout.LabelField("发布阶段："+gate.StageLabel,EditorStyles.wordWrappedMiniLabel);
                if(gate.DevelopmentAssetRoots.Count>0)
                    EditorGUILayout.LabelField("开发隔离目录："+string.Join(", ",gate.DevelopmentAssetRoots),EditorStyles.wordWrappedMiniLabel);
            }
            using(EditorUiGUILayout.Section("当前状态"))
            {
                EditorGUILayout.LabelField(entry.Adapter.ReadStatus(),EditorStyles.wordWrappedLabel);
                if(definition.Mode==PreviewMode.Selection)
                {
                    var choices=entry.Adapter.Choices??Array.Empty<PreviewChoice>();
                    if(choices.Count>0)
                    {
                        int found=Enumerable.Range(0,choices.Count).FirstOrDefault(i=>choices[i].Id==selectionId);
                        choice=EditorGUILayout.Popup("候选配置",Mathf.Clamp(found,0,choices.Count-1),choices.Select(c=>c.Title).ToArray());
                        selectionId=choices[choice].Id;
                    }
                    else{selectionId="";EditorGUILayout.HelpBox("没有可用候选；不会自动生成或修改正式配置。",MessageType.Info);}
                }
                string start=definition.Mode==PreviewMode.Selection?"start":"on",stop=definition.Mode==PreviewMode.Selection?"stop":"off";
                if(definition.Mode!=PreviewMode.Information)
                {
                    using(new EditorGUILayout.HorizontalScope())
                    {
                        DrawAction(start,definition.Mode==PreviewMode.Selection?"试用选中候选":"开启",entry,context);
                        DrawAction(stop,"关闭并恢复",entry,context);
                    }
                    string reason=controller.CanExecute(definition.Id,new PreviewRequest(start,selectionId,PreviewOrigin.Dashboard));
                    if(reason!=null)EditorGUILayout.LabelField(reason,EditorStyles.wordWrappedMiniLabel);
                }
                EditorGUILayout.LabelField(definition.Entrance,EditorStyles.wordWrappedMiniLabel);
            }
            using(EditorUiGUILayout.Section("正式采用与清理"))
            {
                if(GUILayout.Button("查看本项采用清单"))plan=PreviewAdoptionPlan.Describe(new[]{entry});
                if(GUILayout.Button("复制全部采用清单"))EditorGUIUtility.systemCopyBuffer=PreviewAdoptionPlan.Describe(entries);
                if(!string.IsNullOrEmpty(plan))EditorGUILayout.LabelField(plan,EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField("这里只检查和展示接入边界；不修改正式引用、源码或版本计划。",EditorStyles.wordWrappedMiniLabel);
            }
            if(!string.IsNullOrEmpty(message))EditorGUILayout.HelpBox(message,MessageType.Info);
        }
        private void DrawAction(string action,string label,PreviewRegistration entry,EditorWorkspacePanelContext context)
        {
            using(new EditorGUI.DisabledScope(controller.CanExecute(entry.Definition.Id,new PreviewRequest(action,selectionId,PreviewOrigin.Dashboard))!=null))
                if(GUILayout.Button(label))Apply(action,entry.Definition.Id,selectionId,context);
        }
        private async void Apply(string action,string id,string candidate,EditorWorkspacePanelContext context)
        {
            try{message=await controller.ExecuteAsync(action,id,candidate,PreviewOrigin.Dashboard);}
            catch(Exception error){message="操作未成功，已请求清理："+error.Message;}
            finally{if(context?.Owner)context.RequestRepaint();}
        }
    }
}
