#include "bridge_host.hpp"
#include <cassert>
#include <thread>
#include <iostream>
using namespace ao2dc_bridge;
int main(){
    policy p;auto e=p.begin(mode::solo,1|2);
    assert(p.adjust(feature::damage,10,e,mode::solo,true)==10);
    assert(!p.accept(e,4));assert(p.accept(e,1));
    assert(p.adjust(feature::damage,10,e,mode::solo,true)==0);
    assert(p.adjust(feature::damage,-10,e,mode::solo,true)==-10);
    assert(p.adjust(feature::damage,10,e,mode::solo,false)==10);
    assert(p.adjust(feature::damage,10,e,mode::online,true)==10);
    auto n=p.begin(mode::local_coop,1);assert(!p.accept(e,1));assert(p.accept(n,1));
    std::this_thread::sleep_for(std::chrono::milliseconds(1600));
    assert(p.adjust(feature::damage,10,n,mode::local_coop,true)==10);
    assert(p.accept(n,1));p.disconnected();assert(p.current().active==0);
    auto next=p.begin(mode::online,all);assert(!p.accept(next,all));assert(p.current().active==0);
    auto bytes=encode(p.current());assert(bytes[0]=='S'&&get64(bytes.data()+4)==next&&get32(bytes.data()+12)==1);
    std::cout<<"Native policy tests passed.\n";
}

