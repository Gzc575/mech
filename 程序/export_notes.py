"""One readable, generated TXT per delivery. Runtime JSON/config files are untouched."""
from pathlib import Path

def render_notes(report,context=None):
    r=report or {};c=context or {};problems=r.get('problems',[]);review=r.get('review_items',[])
    lines=['MECH-GZC 导出说明','']
    if r:
        lines+=['范围：'+r.get('profile_label','完整运行包'),'来源：'+r.get('source',''),
                '工程文件与资源：%s 个，压缩前约 %.2f MiB'%(r.get('files',0),r.get('bytes',0)/1024**2)]
        if problems:lines+=['状态：未通过文件检查，按你的选择直接导出。缺失项没有生成占位文件。']
        elif review:lines+=['状态：有待核对登记项。未证明这些项无用，未自动删除配置。']
        else:lines+=['状态：所收集文件已完成静态依赖检查；未验证现场运行。']
        if r.get('solution_profile')=='basic':lines+=['基础精简包省略部分资源，不能保证独立运行全部功能。']
        lines+=['打开方式：使用兼容版本 Mech-Mind 软件打开“便携方案”内的 .msoln；单独工程导出则打开本目录 .msoln。',
                '原方案未修改。运行所需的 JSON、脚本和配置保留；本工具只新增这一份说明。']
        recipes=r.get('recipes',[]);lines+=['','参数配方：%d 份，保留全部配方编号、参数及原当前选择。'%len(recipes)]
        lines += ['  '+row['file'] for row in recipes]
        if r.get('solution_profile')=='virtual':
            lines+=['','虚拟回放：导出副本已切到虚拟模式；各日期分别保存。']
            for row in r.get('selected_projects',[]):lines+=['  '+row['name']+'：默认 '+row['default_date']+'；包含 '+', '.join(row['dates'])]
            for row in r.get('frame_selection',[]):lines+=['  帧选择：'+str(row)]
            lines+=['在 Vision 虚拟数据设置中切换其他已带日期。实际能否回放还需在目标电脑核对。']
        elif r.get('data_filter_active'):
            lines+=['','采集 data：仅带勾选日期；未选日期一律不带，相机模式保持原值。']
            if not r.get('data_selection'):lines+=['  本次未选择 data。']
            for row in r.get('data_selection',[]):lines+=['  '+row['name']+'：'+', '.join(row['dates'])]
        if r.get('data_excluded_references'):
            lines+=['注意：以下工程引用了未勾选的 data，相关回放可能缺输入：']
            lines+=['  '+str(row) for row in r['data_excluded_references']]
    if c:
        lines+=['','日志：'+('、'.join(c.get('components',[])) or '未选择'),
                '日志范围：'+{'today':'仅当日 '+str(c.get('log_day','')),'html':'仅 HTML','all':'全部日志','range':f"{c.get('log_from')} 至 {c.get('log_through')}"}.get(c.get('log_mode'),'全部日志'),
                '收集日志文件：'+str(c.get('log_file_count',0))+' 个']
    lines+=['','必须处理的缺失 / 配置问题：'+str(len(problems))+' 处']
    for i,row in enumerate(problems,1):lines+=['%d. %s'%(i,row.get('file','')),'   引用：'+str(row.get('value','')),'   原因：'+row.get('reason','')]
    lines+=['','可能残留 / 待核对登记：'+str(len(review))+' 处（不阻断导出）']
    for i,row in enumerate(review,1):lines+=['%d. %s'%(i,row.get('file','')),'   引用：'+str(row.get('value','')),'   字段：'+row.get('field',''),'   依据：'+row.get('assessment',''),'   详情：'+row.get('reason','')]
    omitted=r.get('profile_omissions',[])
    if omitted:
        lines+=['','基础范围省略的依赖：'+str(len(omitted))+' 项']
        lines+=['  '+row['exported']+'：'+row.get('reason','') for row in omitted]
    if r.get('rewrites'):
        lines+=['','仅导出副本的路径调整：']
        lines+=['  '+row['file']+' / '+row.get('field','')+'：'+str(row.get('original',''))+' → '+str(row.get('exported','')) for row in r['rewrites']]
    if r.get('notes'):lines+=['','其他检查说明：']+['  '+str(row) for row in r['notes']]
    if r.get('selected_files'):
        lines+=['','所带方案文件清单：']
        lines+=['  '+row['exported']+' (%s 字节)'%row['bytes'] for row in r['selected_files']]
    lines+=['','文件检查与 ZIP 校验不代表已验证真实机器人、PLC、相机或工程流程。']
    return '\n'.join(lines)+'\n'

def write_notes(folder,report,context=None):
    folder=Path(folder);name='导出说明.txt';path=folder/name;index=1
    # A source project can legitimately contain a same-named runtime document.
    while path.exists():
        name='MECH-GZC导出说明'+('' if index==1 else '_'+str(index))+'.txt';path=folder/name;index+=1
    path.write_text(render_notes(report,context),encoding='utf-8-sig')
    return path
