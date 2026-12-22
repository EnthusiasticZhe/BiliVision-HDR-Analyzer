// x64 read-only ETW consumer for one HDR Analyzer process. No GPU device, file trace or injection.
#define NOMINMAX
#include <windows.h>
#include <evntrace.h>
#include <evntcons.h>
#include <tdh.h>
#include <cstdio>
#include <string>
#include <thread>
#include <atomic>
#include <map>
#include <vector>
#include <mutex>
#include <algorithm>

using namespace std;
struct Provider { GUID id{}; const char* name; vector<USHORT> events; };
static GUID guid(const wchar_t* text) {
    GUID g{}; if (FAILED(CLSIDFromString(text,&g))) abort(); return g;
}
static Provider providers[] = {
    {guid(L"{A4112D1A-6DFA-476E-BB75-E350D24934E1}"),"VP",{103,104,119,121,122,125,127,130}},
    {guid(L"{8F2048E0-F260-4F57-A8D1-932376291682}"),"ME",{125,146,149,159,165,249,250,267,268,290,291,307,310,312,325,393,394}},
    {guid(L"{DB6F6DDB-AC77-4E88-8253-819DF9BBF140}"),"D11",{1722,1723,1814}},
    {guid(L"{CA11C036-0102-4A2D-A6AD-F03CFED5D3C9}"),"DXGI",{55,56,69}}
};
static Provider loop{guid(L"{30A252DA-9D83-4E66-AB51-350843E0A1DF}"),"Test",{42}};
static DWORD target;
static atomic<bool> verified=false;
static mutex writeLock;
static void sendLine(const string& line){
    lock_guard<mutex> l(writeLock);
    puts(line.c_str()); fflush(stdout);
}
static string field(EVENT_RECORD* e,const wchar_t* name,const wchar_t* parent=nullptr) {
    PROPERTY_DATA_DESCRIPTOR desc[2]{};
    desc[0].PropertyName=(ULONGLONG)(parent?parent:name); desc[0].ArrayIndex=ULONG_MAX;
    desc[1].PropertyName=(ULONGLONG)name; desc[1].ArrayIndex=ULONG_MAX;
    ULONG val=0;
    auto status=TdhGetProperty(e,0,nullptr,parent?2:1,desc,sizeof(val),(BYTE*)&val);
    return status==ERROR_SUCCESS?to_string(val):"?";
}
static string pts(EVENT_RECORD* e){
    PROPERTY_DATA_DESCRIPTOR d{};
    d.PropertyName=(ULONGLONG)L"sampleTime";d.ArrayIndex=ULONG_MAX;
    LONGLONG t=0;
    return TdhGetProperty(e,0,nullptr,1,&d,sizeof(t),(BYTE*)&t)==ERROR_SUCCESS?to_string(t):"?";
}
static string fields(EVENT_RECORD* e) {
    auto u=[e](const wchar_t* name){return field(e,name);};
    const auto& id=e->EventHeader.ProviderId;
    auto n=e->EventHeader.EventDescriptor.Id;
    if(id==providers[0].id) {
        switch(n){
        case 103:case 119:
            return " in="+u(L"SourceFormat")+" out="+u(L"DestFormat")+" src="+u(L"srcColorSp")+" dst="+u(L"dstColorSp")+
              " lin="+u(n==103?L"MaxLuminanceIn":L"lightLevelIn")+" lout="+u(n==103?L"MaxLuminanceOut":L"lightLevelOut")+
              " w="+u(n==103?L"DestWidth":L"uiOutWidth")+" h="+u(n==103?L"DestHeight":L"uiOutHeight");
        case 121:case 122:return " max="+u(L"MaxLuminance")+" min="+u(L"MinLuminance");
        case 104:case 130:return " hr="+u(L"hr");
        case 125:case 127:return " wrapper=1";
        }
    }else if(id==providers[1].id){
        switch(n){
        case 125:return " first=1 w="+u(L"width")+" h="+u(L"height");
        case 146:case 149:case 310:case 312:case 394:return " observed=1";
        case 159:case 250:return " fmt="+u(n==159?L"Format":L"DxgiFormat")+" cs="+u(L"ColorSpaceType")+" w="+u(L"Width")+" h="+u(L"Height")+(n==250?" decode="+u(L"IsDecode"):"");
        case 165:return " hr="+u(L"hr")+" mode="+u(L"CompMode");
        case 249:return " state="+u(L"DecodeSwapchainState");
        case 267:return " display="+u(L"IsDisplayMetadata")+" max="+u(L"MaxLuminance")+" min="+u(L"MinLuminance");
        case 268:case 393:return " edr="+u(L"Enabled")+" content="+u(L"ContentMaxLuminance")+" display="+u(L"DisplayMaxLuminance")+
           " policy="+u(L"IsBrightnessPolicyActive")+" lower="+u(L"IsLowerScreenBrightnessActive")+(n==393?" hdr="+u(L"EnableHDRForPlayback"):"");
        case 290:return " fmt="+u(L"Format")+" cs="+u(L"colorSpaceType")+" w="+u(L"width")+" h="+u(L"height");
        case 291:return " direct="+u(L"IsDirectPresentation")+" pts="+pts(e);
        case 307:return " scanout="+u(L"ScanoutType");
        case 325:return " found="+u(L"WasFound")+" kind="+u(L"InstanceKind");
        }
    }else if(id==providers[2].id){
        if(n==1722) {
            const auto p=L"pVideoDesc->TID_D3D11_VIDEO_DECODER_DESC";
            return " fmt="+field(e,L"OutputFormat",p)+" w="+field(e,L"SampleWidth",p)+" h="+field(e,L"SampleHeight",p);
        }
        if(n==1723)return " hr="+u(L"m_Ret");
        if(n==1814)return " in="+u(L"SourceFormat")+" out="+u(L"DestFormat")+" src="+u(L"SourceColorspace")+" dst="+u(L"DestColorspace")+
            " w="+u(L"DestWidth")+" h="+u(L"DestHeight");
    }else if(id==providers[3].id){
        if(n==55)return " planes="+u(L"NumPlanes");
        if(n==56)return " hr="+u(L"Result");
        if(n==69)return " cs="+u(L"ColorSpace");
    }
    return "";
}
// Local fixture only. Read through this computer's MSVProc TDH schema without
// publishing a synthetic video event to the trace session or attaching a GPU.
static bool schemaTest(){
    EVENT_RECORD e{};
    e.EventHeader.ProviderId=providers[0].id;
    e.EventHeader.EventDescriptor.Id=103;
    e.EventHeader.Flags=EVENT_HEADER_FLAG_64_BIT_HEADER;
    ULONG payload[22]{};
    payload[12]=3840; payload[13]=2160; payload[14]=104; payload[15]=24;
    payload[18]=1000; payload[19]=2000; payload[20]=18; payload[21]=12;
    e.UserData=payload;
    e.UserDataLength=sizeof(payload);
    auto actual=fields(&e);
    bool ok=actual==" in=104 out=24 src=18 dst=12 lin=1000 lout=2000 w=3840 h=2160";
    sendLine(string("TEST VP103-schema=")+(ok?"pass":"fail")+actual);
    return ok;
}
struct History { string last; ULONGLONG sent=0; unsigned total=0; };
static map<string,History> values;
static void WINAPI record(EVENT_RECORD* e) noexcept {
    if(e->EventHeader.ProcessId!=target)return;
    const auto& h=e->EventHeader;
    if(h.ProviderId==loop.id && h.EventDescriptor.Id==42){verified=true;return;}
    try {
        for(const auto& p:providers){
            if(h.ProviderId!=p.id)continue;
            auto n=h.EventDescriptor.Id;
            if(find(p.events.begin(),p.events.end(),n)==p.events.end())return;
            auto key=p.name+to_string(n);
            auto& stat=values[key];
            ++stat.total;
            auto now=GetTickCount64();
            // Sample noisy frame events. Keep initial configuration and state changes.
            if(stat.total>1 && (key=="VP125"||key=="VP104"||key=="ME312"||key=="ME310") && now-stat.sent<1000)return;
            string detail=fields(e);
            if(detail.empty())return;
            if(n!=291 && stat.total>1 && now-stat.sent<(stat.last==detail?2000ULL:100ULL))return;
            stat.last=detail;stat.sent=now;
            sendLine(key+detail+" total="+to_string(stat.total)+" ft="+to_string(h.TimeStamp.QuadPart));
            return;
        }
    }catch(...){}
}
static ULONG enable(TRACEHANDLE session,const Provider& p){
    struct Ids { BOOLEAN filter; BYTE reserved; USHORT count; USHORT ids[32]; } ids{};
    ids.filter=TRUE;ids.count=(USHORT)p.events.size();
    copy(p.events.begin(),p.events.end(),ids.ids);
    EVENT_FILTER_DESCRIPTOR filters[2]{
        {(ULONGLONG)&target,sizeof(target),EVENT_FILTER_TYPE_PID},
        {(ULONGLONG)&ids,(ULONG)(4+2*ids.count),EVENT_FILTER_TYPE_EVENT_ID}
    };
    ENABLE_TRACE_PARAMETERS params{};
    params.Version=ENABLE_TRACE_PARAMETERS_VERSION_2;
    params.EnableFilterDesc=filters;params.FilterDescCount=2;
    return EnableTraceEx2(session,&p.id,EVENT_CONTROL_CODE_ENABLE_PROVIDER,TRACE_LEVEL_VERBOSE,~0ULL,0,1000,&params);
}
struct Properties { EVENT_TRACE_PROPERTIES prop; wchar_t name[160]; };
static int run(bool test,HANDLE parent){
    wstring name=L"BiliVision.HDRAnalyzer."+to_wstring(GetCurrentProcessId());
    Properties props{};
    auto& p=props.prop;
    p.Wnode.BufferSize=sizeof(props);p.Wnode.Flags=WNODE_FLAG_TRACED_GUID;p.Wnode.ClientContext=1;
    p.LogFileMode=EVENT_TRACE_REAL_TIME_MODE|EVENT_TRACE_NO_PER_PROCESSOR_BUFFERING;
    p.BufferSize=32;p.MinimumBuffers=4;p.MaximumBuffers=32;p.FlushTimer=1;
    p.LoggerNameOffset=offsetof(Properties,name);
    TRACEHANDLE session=0;
    auto rc=StartTraceW(&session,name.c_str(),&p);
    if(rc){sendLine("ERROR start="+to_string(rc));return 2;}
    struct Owner {
        TRACEHANDLE h; Properties& data;
        ULONG stop(){
            if(!h)return 0;
            auto status=ControlTraceW(h,nullptr,&data.prop,EVENT_TRACE_CONTROL_STOP);
            if(!status)h=0;
            return status;
        }
        ~Owner(){stop();}
    } owner{session,props};
    EVENT_TRACE_LOGFILEW handle{};
    handle.LoggerName=name.data();
    handle.ProcessTraceMode=PROCESS_TRACE_MODE_REAL_TIME|PROCESS_TRACE_MODE_EVENT_RECORD;
    handle.EventRecordCallback=record;
    auto reader=OpenTraceW(&handle);
    if(reader==INVALID_PROCESSTRACE_HANDLE){sendLine("ERROR open="+to_string(GetLastError()));return 3;}
    atomic<bool> done=false;
    thread consume([&]{auto r=ProcessTrace(&reader,1,nullptr,nullptr);done=true;if(r)sendLine("ERROR process="+to_string(r));});
    string status="READY";
    int active=0;
    for(auto& provider:providers){
        rc=enable(session,provider); if(!rc)active++;
        status+=" "+string(provider.name)+"="+to_string(rc);
    }
    sendLine(status);
    if(test){
        REGHANDLE reg{};
        EVENT_DESCRIPTOR evt{};evt.Id=42;evt.Level=4;evt.Keyword=1;
        if(EventRegister(&loop.id,nullptr,nullptr,&reg)==ERROR_SUCCESS){
            if(enable(session,loop)==0){
                for(int i=0;i<35 && !verified;i++){EventWrite(reg,&evt,0,nullptr);Sleep(100);}
            }
            EventUnregister(reg);
        }
        sendLine(verified?"TEST loopback=pass":"TEST loopback=fail");
    }else if(active){
        HANDLE input=GetStdHandle(STD_INPUT_HANDLE);
        while(!done && WaitForSingleObject(parent,150)==WAIT_TIMEOUT){
            DWORD size=0;
            if(!PeekNamedPipe(input,nullptr,0,nullptr,&size,nullptr)||size)break;
        }
    }
    auto stop=owner.stop();
    if(stop)CloseTrace(reader);
    consume.join();
    if(!stop)CloseTrace(reader);
    string counts="STOP status="+to_string(stop)+" lost="+to_string(p.EventsLost)+" buffersLost="+to_string(p.RealTimeBuffersLost);
    for(auto& [key,v]:values)counts+=" "+key+"="+to_string(v.total);
    sendLine(counts);
    return stop||!active||(test&&!verified)?4:0;
}
int wmain(int argc,wchar_t** argv){
    if(argc!=2)return 1;
    bool test=wcscmp(argv[1],L"--self-test")==0;
    target=test?GetCurrentProcessId():wcstoul(argv[1],nullptr,10);
    HANDLE process=OpenProcess(SYNCHRONIZE|PROCESS_QUERY_LIMITED_INFORMATION,FALSE,target);
    if(!process)return 1;
    wchar_t path[MAX_PATH*4];DWORD len=_countof(path);
    if(!test && (!QueryFullProcessImageNameW(process,0,path,&len)|| !wcsrchr(path,L'\\') ||
        _wcsicmp(wcsrchr(path,L'\\')+1,L"BiliVision.HDRAnalyzer.exe")!=0)){CloseHandle(process);return 1;}
    bool schemaOk=!test||schemaTest();
    auto result=run(test,process);CloseHandle(process);return schemaOk?result:5;
}
