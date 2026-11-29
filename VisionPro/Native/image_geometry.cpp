#include "image_geometry.h"
#include "bridge_support.h"
#include <opencv2/imgcodecs.hpp>
#include <opencv2/geometry.hpp>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <memory>
#include <vector>

namespace {
using Kind = VpGeometryKind;
void require(bool condition,const char* message) {
    if(!condition) throw std::invalid_argument(message);
}
void validate_size(int width,int height) {
    require(width>0 && height>0 && width<=16384 && height<=16384 &&
        static_cast<int64_t>(width)*height<=40000000,"Geometry image exceeds allowed dimensions or 40 megapixels.");
}
const cv::Mat& image(const void* handle) {
    const auto& source=vw::matrix(handle);
    require((source.depth()==CV_8U || source.depth()==CV_16U) &&
        (source.channels()==1 || source.channels()==3),"Geometry requires unsigned Mono/BGR 8/16-bit.");
    validate_size(source.cols,source.rows);
    return source;
}
int interpolation(int value) {
    require(value==0 || value==1,"Invalid geometry interpolation.");
    return value==0 ? cv::INTER_NEAREST : cv::INTER_LINEAR;
}

void validate_projection(const cv::Matx33d& matrix,cv::Size size) {
    const cv::Point2d corners[]={{0,0},{static_cast<double>(size.width-1),0},
        {static_cast<double>(size.width-1),static_cast<double>(size.height-1)},
        {0,static_cast<double>(size.height-1)}};
    int sign=0;
    for(const auto& p:corners) {
        const cv::Vec3d projected=matrix*cv::Vec3d(p.x,p.y,1);
        const double d=projected[2];
        const double bound=std::abs(matrix(2,0)*p.x)+std::abs(matrix(2,1)*p.y)+std::abs(matrix(2,2));
        require(std::isfinite(d) && bound>0 && std::abs(d)>1e-9*bound,
            "Geometry projection reaches a singular horizon.");
        const int next=d>0 ? 1 : -1;
        require(sign==0 || sign==next,"Geometry horizon crosses the image canvas.");
        sign=next;
        require(std::isfinite(projected[0]/d) && std::isfinite(projected[1]/d) &&
            std::abs(projected[0]/d)<=1e7 && std::abs(projected[1]/d)<=1e7,
            "Geometry projection exceeds supported coordinate range.");
    }
}

cv::Matx33d checked_matrix(const double* values,int count,cv::Size source,cv::Size destination) {
    require(values && (count==6 || count==9),"Invalid geometry matrix length.");
    cv::Matx33d matrix=cv::Matx33d::eye();
    for(int i=0;i<count;++i) {
        require(std::isfinite(values[i]) && std::abs(values[i])<=1e12,"Invalid geometry matrix coefficient.");
        matrix.val[i]=values[i];
    }
    // Scale-invariant conditioning in normalized pixel coordinates, not physical calibration.
    const double sw=std::max(1,source.width-1), sh=std::max(1,source.height-1);
    const double dw=std::max(1,destination.width-1), dh=std::max(1,destination.height-1);
    if(count==9) {
        double scale=0;
        for(double v:matrix.val) scale=std::max(scale,std::abs(v));
        require(scale>0,"Empty geometry matrix.");
        matrix*=1.0/scale;
    }
    const auto normalized=cv::Matx33d(1/dw,0,0,0,1/dh,0,0,0,1)*matrix*
        cv::Matx33d(sw,0,0,0,sh,0,0,0,1);
    cv::Mat singular;
    cv::SVD::compute(cv::Mat(normalized),singular);
    require(singular.total()==3 && singular.at<double>(2)>singular.at<double>(0)*1e-10,
        "Singular or ill-conditioned geometry matrix.");
    validate_projection(matrix,source);
    validate_projection(matrix.inv(cv::DECOMP_LU),destination);
    return matrix;
}

using Png=std::vector<unsigned char>;
}

int vp_geometry_transform(const void* handle,const VpGeometryOptions* options,
    const double* matrix,int matrix_count,void** output) {
    return vw::guard([&] {
        require(output!=nullptr,"Missing geometry output.");
        *output=nullptr;
        require(options!=nullptr,"Missing geometry options.");
        const auto& source=image(handle);
        const auto& p=*options;
        require(p.kind>=0 && p.kind<=static_cast<int>(Kind::Perspective),"Invalid geometry operation.");
        const auto kind=static_cast<Kind>(p.kind);
        const int interp=interpolation(p.interpolation);
        require(std::isfinite(p.degrees),"Nonfinite rotation angle.");
        require((kind==Kind::Affine && matrix_count==6) ||
            (kind==Kind::Perspective && matrix_count==9) ||
            (kind!=Kind::Affine && kind!=Kind::Perspective && matrix_count==0),
            "Matrix length does not match geometry operation.");
        require((kind==Kind::Rotate || p.degrees==0) &&
            (kind==Kind::Crop || (p.x==0 && p.y==0)) &&
            (kind==Kind::Flip || p.flip==0),"Unused geometry parameters must be zero.");
        cv::Mat result;
        switch(kind) {
        case Kind::Resize:
            validate_size(p.width,p.height);
            cv::resize(source,result,{p.width,p.height},0,0,interp);
            break;
        case Kind::Rotate: {
            require(p.width==0 && p.height==0 && std::abs(p.degrees)<=360,"Rotation uses source canvas and angle [-360,360].");
            const auto m=cv::getRotationMatrix2D(cv::Point2f((source.cols-1)*0.5f,(source.rows-1)*0.5f),p.degrees,1);
            cv::warpAffine(source,result,m,source.size(),interp,cv::BORDER_CONSTANT,cv::Scalar::all(0));
            break;
        }
        case Kind::Flip:
            require(p.width==0 && p.height==0 && p.interpolation==0 && p.flip>=0 && p.flip<=2,
                "Flip requires a valid direction and no other parameters.");
            cv::flip(source,result,p.flip==0 ? 1 : p.flip==1 ? 0 : -1);
            break;
        case Kind::Crop:
            require(p.interpolation==0 && p.x>=0 && p.y>=0 && p.width>0 && p.height>0 &&
                static_cast<int64_t>(p.x)+p.width<=source.cols && static_cast<int64_t>(p.y)+p.height<=source.rows,
                "Crop must be completely inside source image.");
            result=source(cv::Rect(p.x,p.y,p.width,p.height)).clone();
            break;
        case Kind::Affine: case Kind::Perspective: {
            validate_size(p.width,p.height);
            const cv::Size size(p.width,p.height);
            auto m=checked_matrix(matrix,matrix_count,source.size(),size);
            if(kind==Kind::Affine)
                cv::warpAffine(source,result,cv::Mat(m).rowRange(0,2),size,interp,cv::BORDER_CONSTANT,cv::Scalar::all(0));
            else
                cv::warpPerspective(source,result,cv::Mat(m),size,interp,cv::BORDER_CONSTANT,cv::Scalar::all(0));
            break;
        }
        }
        require(!result.empty() && result.type()==source.type(),"Geometry result format mismatch.");
        *output=new cv::Mat(std::move(result));
    });
}

int vp_geometry_png(const void* handle,void** output,int* length) {
    return vw::guard([&] {
        require(output && length,"Missing PNG output.");
        *output=nullptr;
        *length=0;
        auto encoded=std::make_unique<Png>();
        require(cv::imencode(".png",image(handle),*encoded,{cv::IMWRITE_PNG_COMPRESSION,3}),
            "PNG encoding failed.");
        require(!encoded->empty() && encoded->size()<=128u*1024u*1024u,
            "PNG exceeds the product's 128 MiB encoded image limit.");
        *length=static_cast<int>(encoded->size());
        *output=encoded.release();
    });
}

int vp_geometry_png_copy(const void* handle,unsigned char* bytes,int capacity) {
    return vw::guard([&] {
        require(handle && bytes,"Missing PNG buffer.");
        const auto& encoded=*static_cast<const Png*>(handle);
        require(capacity>=0 && static_cast<size_t>(capacity)==encoded.size(),"PNG buffer capacity mismatch.");
        std::memcpy(bytes,encoded.data(),encoded.size());
    });
}

void vp_geometry_png_release(void* encoded) { delete static_cast<Png*>(encoded); }
