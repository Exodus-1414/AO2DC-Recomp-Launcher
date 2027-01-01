// Synthetic process for transport tests only. Never run as a game or ship it to users.
#include "bridge_windows.hpp"
#include <iostream>
#include <thread>
using namespace ao2dc_bridge;
int main(){
    policy p;auto epoch=p.begin(mode::solo,1|2);
    transport link(p);if(!link.connect())return 2;
    bool saw_enabled=false,saw_online=false;
    for(int i=0;i<60;i++){
        if(!link.poll())return saw_enabled&&saw_online?0:3;
        auto s=p.current();
        if(!saw_enabled && (s.active&1)){
            if(p.adjust(feature::damage,50,epoch,mode::solo,true)!=0
                ||p.adjust(feature::damage,50,epoch,mode::solo,false)!=50)return 4;
            saw_enabled=true;
        }else if(saw_enabled&&!saw_online){
            epoch=p.begin(mode::online,1|2);saw_online=true;
        }else if(saw_online && p.adjust(feature::damage,50,epoch,mode::online,true)!=50)return 5;
        std::this_thread::sleep_for(std::chrono::milliseconds(180));
    }
    return saw_enabled&&saw_online?0:6;
}

