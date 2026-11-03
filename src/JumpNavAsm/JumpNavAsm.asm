; Dev-only navigation helper. Derived from isolated ASM PoC; no CRT/IPC/ACK.
option casemap:none
EXTERN __imp_GetCommandLineW:QWORD
EXTERN __imp_FindWindowExW:QWORD
EXTERN __imp_PostMessageW:QWORD
EXTERN __imp_ExitProcess:QWORD
PUBLIC EntryPoint
.const
; Single deliberate image VA: keeps a real DIR64 relocation for ASLR.
; No executable instruction uses an absolute image VA.
RelocationAnchor dq OFFSET EntryPoint
INCLUDE NavWindowClass.g.inc
.code
EntryPoint PROC FRAME
 sub rsp,28h
 .allocstack 28h
 .endprolog
 call qword ptr [__imp_GetCommandLineW]
 test rax,rax
 jz finish
 mov r10,rax
 mov r11,rax
 mov ecx,32767
scan_end:
 cmp word ptr [r11],0
 je found_end
 add r11,2
 dec ecx
 jnz scan_end
 jmp finish
found_end:
 mov rax,r11
 sub rax,r10
 cmp rax,10                ; minimum: "x" n, five UTF-16 units
 jb finish
 cmp word ptr [r10],22h
 jne finish
 cmp word ptr [r11-6],22h
 jne finish
 cmp word ptr [r11-4],20h
 jne finish
 movzx eax,word ptr [r11-2]
 cmp eax,'n'
 je check_quotes
 cmp eax,'p'
 jne finish
check_quotes:
 mov dword ptr [rsp+20h],eax ; outside callee shadow space
 lea rax,[r10+2]
 lea rdx,[r11-6]
check_exe:
 cmp rax,rdx
 jae send_nav
 cmp word ptr [rax],22h
 je finish                 ; reject embedded/multiple quotes
 add rax,2
 jmp check_exe
send_nav:
 mov rcx,-3                ; HWND_MESSAGE, sign-extended pointer
 xor edx,edx
 lea r8,WindowClass        ; MASM encodes RIP-relative LEA
 xor r9d,r9d
 call qword ptr [__imp_FindWindowExW]
 test rax,rax
 jz finish
 mov rcx,rax
 mov edx,8050h
 mov r8d,dword ptr [rsp+20h]
 xor r9d,r9d
 call qword ptr [__imp_PostMessageW]
finish:
 xor ecx,ecx
 call qword ptr [__imp_ExitProcess]
 add rsp,28h               ; unreachable if ExitProcess obeys its contract
 ret
EntryPoint ENDP
END
