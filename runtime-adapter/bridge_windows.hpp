#pragma once
#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <algorithm>
#include <string>
#include <string_view>
#include "bridge_host.hpp"

namespace ao2dc_bridge {
// Own on a dedicated worker thread, not an audio/render/game thread.
// No DLL loading or injection; the cooperating host links this source itself.
class transport {
    HANDLE pipe_=INVALID_HANDLE_VALUE;
    policy& policy_;
    static int hex(wchar_t c){return c>=L'0'&&c<=L'9'?c-L'0':c>=L'A'&&c<=L'F'?c-L'A'+10:-1;}
    static std::wstring env(const wchar_t* name){
        wchar_t data[128]{};DWORD count=GetEnvironmentVariableW(name,data,128);
        return count&&count<128?std::wstring(data,count):std::wstring();
    }
    bool transfer(bool write,std::uint8_t* data,DWORD size) {
        DWORD offset=0;
        while(offset<size){
            OVERLAPPED op{};op.hEvent=CreateEventW(nullptr,TRUE,FALSE,nullptr);
            if(!op.hEvent)return false;
            DWORD done=0;BOOL ok=write?WriteFile(pipe_,data+offset,size-offset,&done,&op):ReadFile(pipe_,data+offset,size-offset,&done,&op);
            if(!ok&&GetLastError()==ERROR_IO_PENDING){
                DWORD wait=WaitForSingleObject(op.hEvent,1000);
                if(wait==WAIT_OBJECT_0)ok=GetOverlappedResult(pipe_,&op,&done,FALSE);
                else {
                    // Wait for cancellation completion before releasing OVERLAPPED storage.
                    CancelIoEx(pipe_,&op);GetOverlappedResult(pipe_,&op,&done,TRUE);ok=FALSE;
                }
            }
            CloseHandle(op.hEvent);
            if(!ok||!done)return false;offset+=done;
        }
        return true;
    }
public:
    explicit transport(policy& p):policy_(p){}
    transport(const transport&)=delete;transport& operator=(const transport&)=delete;
    ~transport(){close();}
    void close(){if(pipe_!=INVALID_HANDLE_VALUE){CloseHandle(pipe_);pipe_=INVALID_HANDLE_VALUE;}policy_.disconnected();}
    bool connect() {
        close();
        const auto name=env(L"AO2DC_BRIDGE_PIPE"),token=env(L"AO2DC_BRIDGE_TOKEN");
        constexpr std::wstring_view prefix=L"AO2DC-Runtime-";
        if(!name.starts_with(prefix)||name.size()!=prefix.size()+32||token.size()!=32)return false;
        for(auto c:std::wstring_view(name).substr(prefix.size()))if(hex(c)<0)return false;
        std::array<std::uint8_t,20> hello{'A','2','R','1'};
        for(std::size_t i=0;i<16;++i){int hi=hex(token[i*2]),lo=hex(token[i*2+1]);if(hi<0||lo<0)return false;hello[4+i]=static_cast<std::uint8_t>((hi<<4)|lo);}
        const auto path=std::wstring(L"\\\\.\\pipe\\")+name;
        pipe_=CreateFileW(path.c_str(),GENERIC_READ|GENERIC_WRITE,0,nullptr,OPEN_EXISTING,FILE_FLAG_OVERLAPPED,nullptr);
        if(pipe_==INVALID_HANDLE_VALUE)return false;
        if(!transfer(true,hello.data(),static_cast<DWORD>(hello.size()))){close();return false;}
        return true;
    }
    bool poll() {
        if(pipe_==INVALID_HANDLE_VALUE)return false;
        const auto snapshot=policy_.current();auto frame=encode(snapshot);
        std::array<std::uint8_t,16> reply{};
        if(!transfer(true,frame.data(),static_cast<DWORD>(frame.size()))||!transfer(false,reply.data(),static_cast<DWORD>(reply.size()))
          ||reply[0]!='C'||reply[1]!='M'||reply[2]!='N'||reply[3]!='D') {close();return false;}
        auto epoch=get64(reply.data()+4);auto requested=get32(reply.data()+12);
        if(epoch!=snapshot.epoch||(requested&~snapshot.supported)||(!offline(snapshot.session)&&requested)){close();return false;}
        // A legitimate online/unknown host can still report status with an all-off response.
        if(!offline(snapshot.session)){policy_.disconnected();return true;}
        policy_.accept(epoch,requested); // A concurrently changed session rejects a stale response.
        return true;
    }
};
}
#endif

