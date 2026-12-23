package core

import (
	"crypto/rsa"
	"crypto/sha256"
	"crypto/x509"
	"encoding/binary"
	"fmt"
	"math/big"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"unsafe"

	"golang.org/x/sys/windows"
)

var ncrypt = windows.NewLazySystemDLL("ncrypt.dll")
var (
	openProvider = ncrypt.NewProc("NCryptOpenStorageProvider")
	openKey      = ncrypt.NewProc("NCryptOpenKey")
	createKey    = ncrypt.NewProc("NCryptCreatePersistedKey")
	setProperty  = ncrypt.NewProc("NCryptSetProperty")
	finalizeKey  = ncrypt.NewProc("NCryptFinalizeKey")
	exportKey    = ncrypt.NewProc("NCryptExportKey")
	signHash     = ncrypt.NewProc("NCryptSignHash")
	freeObject   = ncrypt.NewProc("NCryptFreeObject")
	deleteKey    = ncrypt.NewProc("NCryptDeleteKey")
)

func utf16(value string) *uint16 {
	p, err := windows.UTF16PtrFromString(value)
	if err != nil {
		panic(err)
	}
	return p
}

type identity struct {
	key    uintptr
	public []byte
}

func loadIdentity(id string, initialize bool) (result identity, err error) {
	var provider, key uintptr
	status, _, _ := openProvider.Call(uintptr(unsafe.Pointer(&provider)), uintptr(unsafe.Pointer(utf16("Microsoft Software Key Storage Provider"))), 0)
	if status != 0 {
		return result, fmt.Errorf("无法打开 Windows CNG 提供程序 (%08X)", status)
	}
	defer freeObject.Call(provider)
	name := utf16("GitBridge.V5." + strings.ReplaceAll(id, "-", ""))
	status, _, _ = openKey.Call(provider, uintptr(unsafe.Pointer(&key)), uintptr(unsafe.Pointer(name)), 0, 0)
	if status == 0x80090016 && initialize {
		status, _, _ = createKey.Call(provider, uintptr(unsafe.Pointer(&key)), uintptr(unsafe.Pointer(utf16("RSA"))), uintptr(unsafe.Pointer(name)), 0, 0)
		if status == 0 {
			length := uint32(2048)
			status, _, _ = setProperty.Call(key, uintptr(unsafe.Pointer(utf16("Length"))), uintptr(unsafe.Pointer(&length)), 4, 0)
			if status == 0 {
				status, _, _ = finalizeKey.Call(key, 0)
			}
			if status != 0 {
				freeObject.Call(key)
			}
		}
	}
	runtime.KeepAlive(name)
	if status != 0 {
		return result, fmt.Errorf("V5 CNG 身份不可用 (%08X)。请恢复原密钥，或使用新配置重新配对", status)
	}
	defer func() {
		if err != nil {
			freeObject.Call(key)
		}
	}()
	blob := make([]byte, 1024)
	var size uint32
	status, _, _ = exportKey.Call(key, 0, uintptr(unsafe.Pointer(utf16("RSAPUBLICBLOB"))), 0, uintptr(unsafe.Pointer(&blob[0])), uintptr(len(blob)), uintptr(unsafe.Pointer(&size)), 0)
	if status != 0 || size < 24 || size > uint32(len(blob)) {
		return result, fmt.Errorf("无法读取 CNG 公钥")
	}
	exponent, modulus := binary.LittleEndian.Uint32(blob[8:12]), binary.LittleEndian.Uint32(blob[12:16])
	if exponent == 0 || exponent > 4 || modulus != 256 || 24+exponent+modulus != size {
		return result, fmt.Errorf("CNG 公钥格式不符")
	}
	e := new(big.Int).SetBytes(blob[24 : 24+exponent])
	n := new(big.Int).SetBytes(blob[24+exponent : size])
	public, err := x509.MarshalPKIXPublicKey(&rsa.PublicKey{N: n, E: int(e.Int64())})
	return identity{key, public}, err
}

func (id identity) sign(data []byte) ([]byte, error) {
	return id.signMode(data,8)
}
func (id identity) signMode(data []byte,mode uintptr)([]byte,error){
type paddingInfo struct {
		algorithm *uint16
		salt      uint32
	}
	padding := paddingInfo{utf16("SHA256"), sha256.Size}
	digest := sha256.Sum256(data)
	sig := make([]byte, 256)
	var length uint32
	status, _, _ := signHash.Call(id.key, uintptr(unsafe.Pointer(&padding)), uintptr(unsafe.Pointer(&digest[0])), sha256.Size, uintptr(unsafe.Pointer(&sig[0])), uintptr(len(sig)), uintptr(unsafe.Pointer(&length)), mode)
	runtime.KeepAlive(padding)
	if status != 0 || length != uint32(len(sig)) {
		return nil, fmt.Errorf("CNG 签名失败 (%08X)", status)
	}
	return sig, nil
}

func openHandle(path string, access, share, disposition uint32) (windows.Handle, error) {
	value, err := windows.UTF16PtrFromString(path)
	if err != nil {
		return windows.InvalidHandle, err
	}
	return windows.CreateFile(value, access, share, nil, disposition, windows.FILE_FLAG_BACKUP_SEMANTICS|windows.FILE_FLAG_OPEN_REPARSE_POINT, 0)
}

func directoryID(path string) (string, error) {
	handle, err := openHandle(path, 0, 7, windows.OPEN_EXISTING)
	if err != nil {
		return "", fmt.Errorf("无法核对目录身份")
	}
	defer windows.CloseHandle(handle)
	var info windows.ByHandleFileInformation
	err = windows.GetFileInformationByHandle(handle, &info)
	if err != nil || info.FileAttributes&windows.FILE_ATTRIBUTE_REPARSE_POINT != 0 || info.FileAttributes&windows.FILE_ATTRIBUTE_DIRECTORY == 0 {
		return "", fmt.Errorf("需要独立的本机目录")
	}
	return fmt.Sprintf("%08x%08x%08x%08x%08x", info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow, info.CreationTime.HighDateTime, info.CreationTime.LowDateTime), nil
}

func localPath(path string) (string, error) {
	if len(path) < 3 || path[1] != ':' || !filepath.IsAbs(path) || strings.ContainsAny(path[2:], ":\x00") {
		return "", fmt.Errorf("请选择本机固定磁盘上的绝对路径")
	}
	path = filepath.Clean(path)
	root := filepath.VolumeName(path) + string(os.PathSeparator)
	if windows.GetDriveType(utf16(root)) != windows.DRIVE_FIXED {
		return "", fmt.Errorf("请选择本机固定磁盘")
	}
	for current := path; current != root; current = filepath.Dir(current) {
		ptr, err := windows.UTF16PtrFromString(current)
		if err != nil {
			return "", fmt.Errorf("路径无效")
		}
		flags, err := windows.GetFileAttributes(ptr)
		if os.IsNotExist(err) || err == windows.ERROR_PATH_NOT_FOUND || err == windows.ERROR_FILE_NOT_FOUND {
			continue
		}
		if err != nil || flags&windows.FILE_ATTRIBUTE_REPARSE_POINT != 0 || strings.HasSuffix(current, ".") || strings.HasSuffix(current, " ") {
			return "", fmt.Errorf("路径不可访问或包含链接、尾部空格或点")
		}
	}
	return path, nil
}
