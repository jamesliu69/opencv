#include "calibration_boards.h"
#include <opencv2/calib.hpp>
#include <opencv2/geometry.hpp>
#include <opencv2/objdetect.hpp>
#include <opencv2/imgproc.hpp>
#include <opencv2/imgcodecs.hpp>
#include <filesystem>
#include <cmath>
#include <iostream>
#include <memory>
#include <stdexcept>
#include <vector>

namespace {
using Image=std::unique_ptr<void,decltype(&vp_image_release)>;
void expect(bool b,const char* msg) { if(!b) throw std::runtime_error(msg); }
void check(int status) { if(status) throw std::runtime_error(vp_error()); }
constexpr int width=960,height=720;
const cv::Matx33d K(950,0,478,0,920,358,0,0,1);
const cv::Vec3d rotations[]={{.22,-.28,.12},{-.34,.19,-.15},{.31,.27,.18},{-.22,-.34,.22},
    {.10,.39,-.23},{-.39,-.13,-.10},{.38,-.08,.30},{-.16,.30,-.34}};
const cv::Vec3d translations[]={{-75,-45,650},{80,-35,710},{15,75,790},{-95,75,670},
    {90,40,740},{40,-100,710},{-20,-50,800},{-85,10,690}};
Image image(const cv::Mat& mat) {
    void* p=nullptr;
    check(vp_samples(mat.ptr<unsigned char>(),static_cast<int>(mat.total()),mat.cols,mat.rows,
        static_cast<int>(mat.step),0,&p));
    return Image(p,vp_image_release);
}
std::vector<cv::Point3f> grid(const VpCalibrationBoard& b) {
    std::vector<cv::Point3f> pts;
    for(int y=0;y<b.rows;++y)
        for(int x=0;x<b.columns;++x) {
            const int gx=b.kind==2 ? 2*x+y%2 : x+(b.kind==3?1:0);
            pts.emplace_back(static_cast<float>(gx*b.square),static_cast<float>((y+(b.kind==3?1:0))*b.square),0.0f);
        }
    return pts;
}
struct Target { cv::Mat pixels; double left,top,step; };
Target target(const VpCalibrationBoard& b) {
    const int step=100;
    if(b.kind==3) {
        cv::aruco::CharucoBoard board({b.columns+1,b.rows+1},static_cast<float>(b.square),
            static_cast<float>(b.marker),cv::aruco::getPredefinedDictionary(b.dictionary));
        cv::Mat pixels;
        board.generateImage({(b.columns+1)*step,(b.rows+1)*step},pixels);
        return {pixels,-.5*b.square/step,-.5*b.square/step,b.square/step};
    }
    const int maxx=b.kind==2 ? (b.columns-1)*2+1 : b.columns-1;
    cv::Mat pixels((b.rows+1)*step,(maxx+2)*step,CV_8U,cv::Scalar(255));
    for(int y=0;y<b.rows;++y)
        for(int x=0;x<b.columns;++x)
            cv::circle(pixels,{(1+(b.kind==2?2*x+y%2:x))*step,(y+1)*step},18,cv::Scalar(0),cv::FILLED);
    return {pixels,-b.square,-b.square,b.square/step};
}
cv::Mat render(const Target& t,int view) {
    std::vector<cv::Point2f> source={{0,0},{float(t.pixels.cols-1),0},
        {float(t.pixels.cols-1),float(t.pixels.rows-1)},{0,float(t.pixels.rows-1)}};
    std::vector<cv::Point3f> physical;
    for(auto p:source) physical.emplace_back(float(t.left+p.x*t.step),float(t.top+p.y*t.step),0.0f);
    std::vector<cv::Point2f> destination;
    cv::projectPoints(physical,rotations[view],translations[view],K,cv::noArray(),destination);
    cv::Mat result;
    cv::warpPerspective(t.pixels,result,cv::getPerspectiveTransform(source,destination),{width,height},
        cv::INTER_LINEAR,cv::BORDER_CONSTANT,cv::Scalar(255));
    return result;
}
double error(const std::vector<float>& xy,const std::vector<cv::Point2f>& expected,bool reverse) {
    double sum=0;
    for(size_t i=0;i<expected.size();++i) {
        const auto truth=expected[reverse?expected.size()-1-i:i];
        const cv::Point2d d(xy[2*i]-truth.x,xy[2*i+1]-truth.y);
        sum+=d.dot(d);
    }
    return std::sqrt(sum/expected.size());
}
void solve(const VpCalibrationBoard& b,const std::vector<float>& xy,double tolerance,double rms_limit,bool exact) {
    double matrix[9],distortion[5],rms,errors[8];
    check(vp_calibration_board_solve(&b,xy.data(),static_cast<int>(xy.size()),8,width,height,matrix,distortion,&rms,errors));
    std::cout<<"board "<<b.kind<<(exact?" exact":" raster")<<" rms "<<rms<<" fx "<<matrix[0]
        <<" fy "<<matrix[4]<<" cx "<<matrix[2]<<" cy "<<matrix[5]<<'\n';
    expect(rms<rms_limit,"Reprojection RMS exceeds tolerance");
    expect(std::abs(matrix[0]-950)<tolerance && std::abs(matrix[4]-920)<tolerance &&
        std::abs(matrix[2]-478)<tolerance && std::abs(matrix[5]-358)<tolerance,"Known intrinsic recovery failed");
    for(double e:errors) expect(std::isfinite(e) && e<rms_limit*2,"Invalid per-view RMS");
    if(exact) {
        expect(std::abs(distortion[0]-.075)<.005 && std::abs(distortion[2]-.001)<.001 &&
            std::abs(distortion[3]+.0015)<.001,"Known distortion recovery failed");
    }
}
void test(const VpCalibrationBoard& b,const std::filesystem::path& fixtures) {
    const auto pts=grid(b);
    const auto board=target(b);
    if(!fixtures.empty()) {
        const auto path=fixtures/("target-"+std::to_string(b.kind)+".png");
        expect(cv::imwrite(path.string(),board.pixels),"Could not write standard board fixture");
    }
    std::vector<float> detected,exact;
    const cv::Vec<double,5> distortion(.075,-.035,.001,-.0015,.005);
    for(int view=0;view<8;++view) {
        std::vector<cv::Point2f> truth;
        cv::projectPoints(pts,rotations[view],translations[view],K,cv::noArray(),truth);
        auto pixels=render(board,view);
        if(!fixtures.empty()) {
            const auto path=fixtures/("board-"+std::to_string(b.kind)+"-"+std::to_string(view)+".png");
            expect(cv::imwrite(path.string(),pixels),"Could not write synthetic board fixture");
        }
        auto source=image(pixels);
        std::vector<float> xy(pts.size()*2);
        int found;
        check(vp_calibration_board_detect(source.get(),&b,xy.data(),static_cast<int>(xy.size()),&found));
        if(!found) std::cerr<<"Detection missing board "<<b.kind<<" view "<<view<<'\n';
        expect(found==1,"Full calibration board not detected");
        const double direct=error(xy,truth,false), reversed=error(xy,truth,true);
        if ((b.kind==3?direct:std::min(direct,reversed))>=1.5) {
            std::cerr<<"Board "<<b.kind<<" view "<<view<<" direct "<<direct<<" reverse "<<reversed<<'\n';
            for (size_t i=0;i<truth.size();++i)
                std::cerr<<i<<": detected "<<xy[2*i]<<","<<xy[2*i+1]<<" expected "<<truth[i]<<'\n';
        }
        expect((b.kind==3?direct:std::min(direct,reversed))<1.5,"Detected points do not match projected truth");
        detected.insert(detected.end(),xy.begin(),xy.end());
        cv::projectPoints(pts,rotations[view],translations[view],K,distortion,truth);
        for(auto p:truth) { exact.push_back(p.x); exact.push_back(p.y); }
    }
    solve(b,exact,.5,.003,true);
    solve(b,detected,25,1,false);
    double matrix[9],dist[5],rms,errors[8];
    std::vector<float> repeated;
    for(int v=0;v<8;++v) repeated.insert(repeated.end(),exact.begin(),exact.begin()+pts.size()*2);
    expect(vp_calibration_board_solve(&b,repeated.data(),static_cast<int>(repeated.size()),8,width,height,matrix,dist,&rms,errors)!=0,
        "Repeated views accepted");
    auto blank=image(cv::Mat(height,width,CV_8U,cv::Scalar(255)));
    std::vector<float> xy(pts.size()*2);
    int found=1;
    check(vp_calibration_board_detect(blank.get(),&b,xy.data(),static_cast<int>(xy.size()),&found));
    expect(found==0,"Blank target detected");
    if(b.kind==3) {
        auto cropped=render(board,0);
        cv::rectangle(cropped,{0,0,width/2,height},cv::Scalar(255),cv::FILLED);
        auto partial=image(cropped);
        check(vp_calibration_board_detect(partial.get(),&b,xy.data(),static_cast<int>(xy.size()),&found));
        expect(found==0,"Partial ChArUco accepted");
        auto invalid=b; invalid.marker=invalid.square;
        expect(vp_calibration_board_detect(partial.get(),&invalid,xy.data(),static_cast<int>(xy.size()),&found)!=0,
            "Invalid marker accepted");
    }
}
}
int main(int argc,char** argv) {
    try {
        const std::filesystem::path fixtures=argc==2?argv[1]:"";
        if(!fixtures.empty()) std::filesystem::create_directories(fixtures);
        test({1,7,6,-1,25,0},fixtures);
        test({2,5,6,-1,25,0},fixtures);
        test({3,6,5,0,25,17},fixtures);
        std::cout<<"Calibration board detection and truth checks passed\n"; return 0;
    } catch(const std::exception& error) { std::cerr<<error.what()<<'\n'; return 1; }
}
